//! `EventSkeleton.cs` 移植 —— 事件骨架与"决策→发生"管道的数据形状。
//!
//! 三段管道:Resolution(决议)→ PendingOccurrence(计划态·可撤销)→
//! OccurredEvent(已发生)。时间单位一律 int tick(ADR-0001)。
//!
//! 2026-XX 抽象清理已把 RefKind / TargetRef / RetractionTrigger /
//! PlayerConfirmation / RevalidationMode / CheckAnchor 全部删除 ——
//! 引擎只剩"决议 → 计划态 → 已发生事件"三段管道(移植忠实保留)。

use crate::core::conditions::ConditionHandle;
use crate::core::target::TargetHandle;

/// 条件算子 —— C# 定义于本文件;Rust 收敛到 [`crate::core::path_condition`]。
pub use crate::core::path_condition::ConditionOp;

/// 决议状态机(ADR-0008 D1)。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ResolutionStatus {
    /// 待执行(等待 scheduledTick)。
    Waiting,
    /// 已落地。
    Triggered,
    /// 已撤销。
    Cancelled,
}

/// C# `class Condition : PathCondition`(JSON 兼容别名)——
/// Rust 里类型别名与 trait `Condition` 同名冲突,直接用 `PathCondition` 即可。
pub type LegacyCondition = crate::core::path_condition::PathCondition;

/// 条件模式(ADR-0008 D6 · 引擎机制层)。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum ConditionMode {
    /// 全部满足(短路:遇 false 停)。
    #[default]
    All,
    /// 任一满足(短路:遇 true 停)。
    Any,
    /// 自定义布尔组合。只允许写"条件间的布尔组合"(由组合器表达)。
    Custom,
}

/// 条件集(ADR-0008 D6 · 简化)。
///
/// **仅在 SubmitResolution 时刻检查一次**(引擎不重算)。
/// 引擎负责语义:Mode.All/Any/Custom + 短路。条件是否满足由
/// `WorldContext` 查询世界状态。
#[derive(Clone, Default)]
pub struct ConditionSet {
    pub mode: ConditionMode,
    /// 条件列表。Rc 共享 = C# `new List<ICondition>(Conditions)` 的浅拷贝语义
    /// (条件本体是纯函数 + 不可变数据,共享即等价)。
    pub conditions: Vec<ConditionHandle>,
    /// [已废弃] 自定义模式的布尔组合表达式字符串。保留仅为兼容旧 JSON,
    /// 不再参与求值。
    pub custom_expression: Option<String>,
}

/// 事件骨架(ADR-0008 D1)。决议携带的"到期后实例化成什么"的模板。
#[derive(Debug, Clone, Default)]
pub struct EventSkeleton {
    pub event_type: Option<String>,
    pub geo: Option<GeoRef>,
    pub secrecy: i32,
    pub level: i32,
    pub description: Option<String>,
}

/// 地理引用(ADR-0006 D1)。
#[derive(Debug, Clone)]
pub struct GeoRef {
    pub place_id: Option<String>,
    pub radius_km: f64,
}

impl GeoRef {
    pub fn new(place_id: Option<String>, radius_km: f64) -> Self {
        GeoRef {
            place_id,
            radius_km,
        }
    }
}

/// 决议(ADR-0008 D1 阶段 1)。
///
/// 这是决策的产出 —— 投票完了之后那个东西以什么形态进入世界。
/// "tick 1.1 定的"= `resolved_tick`;"tick 1.4 发生"= `scheduled_tick`。
#[derive(Clone)]
pub struct Resolution {
    pub id: i32,
    pub resolved_tick: i32,
    pub scheduled_tick: i32,
    pub initiator: Option<TargetHandle>,
    pub targets: Vec<TargetHandle>,
    pub conditions: Option<ConditionSet>,
    pub skeleton: Option<EventSkeleton>,
    pub outcome: ResolutionOutcome,
    pub status: ResolutionStatus,
    pub secrecy_at_resolution: i32,
    pub causes: Vec<i32>,
    pub closed_by: Option<String>,
    pub evidence: Option<ConditionEvidence>,
    pub history_node_id: i32,
}

/// 决议产出(承 ADR-0007 D3)。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ResolutionOutcome {
    Passed,
    Rejected,
}

impl Default for Resolution {
    fn default() -> Self {
        Resolution {
            id: 0,
            resolved_tick: 0,
            scheduled_tick: 0,
            initiator: None,
            targets: Vec::new(),
            conditions: None,
            skeleton: None,
            outcome: ResolutionOutcome::Passed,
            status: ResolutionStatus::Waiting,
            secrecy_at_resolution: 0,
            causes: Vec::new(),
            closed_by: None,
            evidence: None,
            history_node_id: -1,
        }
    }
}

impl Resolution {
    /// 克隆(C# `Resolution.Clone`):决议/骨架按字段拷贝,目标共享 Rc
    /// (C# 的引用拷贝语义);条件集为 Rc 浅列表拷贝 —— 条件本体是
    /// 纯函数 + 不可变数据,共享即等价。
    #[must_use]
    pub fn clone_resolution(&self) -> Self {
        self.clone()
    }
}

/// 证据链(ADR-0008 D8.5)。
#[derive(Debug, Clone, Default)]
pub struct ConditionEvidence {
    pub condition_id: Option<String>,
    pub expected: Option<String>,
    pub actual: Option<String>,
    pub note: Option<String>,
}

impl ConditionEvidence {
    pub fn new(
        condition_id: Option<String>,
        expected: Option<String>,
        actual: Option<String>,
    ) -> Self {
        ConditionEvidence {
            condition_id,
            expected,
            actual,
            note: None,
        }
    }
}

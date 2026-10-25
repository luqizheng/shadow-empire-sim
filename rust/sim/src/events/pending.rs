//! `PendingOccurrence.cs` 移植 —— 管道阶段 2(计划态)与阶段 3(已发生)。
//!
//! 2026-XX 抽象清理已删除所有游戏业务字段(检查点进度 / 撤回痕迹 /
//! 玩家确认挂起 / 条件重算)—— 计划态只保留"决议 → 何时发生 →
//! 已被通知"的最小集合(移植忠实保留)。

use crate::core::target::TargetHandle;
use crate::events::skeleton::{ConditionEvidence, EventSkeleton, ResolutionStatus};

/// 计划态(ADR-0008 D1 阶段 2)。
///
/// 决议被受理后实例化的可撤销态。计划态在 scheduled_tick 之前可被
/// `EventEngine::cancel_pending` 撤销(接缝返回 IsValid? — 调用方决定原因)。
#[derive(Clone)]
pub struct PendingOccurrence {
    pub id: i32,
    pub from_resolution: i32,
    pub scheduled_tick: i32,
    /// 同一 tick 排序的随机 tiebreak 键(按 ADR-0001 D2 分域流)。
    pub tiebreak: f32,
    pub status: ResolutionStatus,
    pub initiator: Option<TargetHandle>,
    pub targets: Vec<TargetHandle>,
    pub skeleton: Option<EventSkeleton>,
    pub resolved_tick: i32,
    pub cause_ids: Vec<i32>,
    pub superseded_by: i32,
    pub closed_by: Option<String>,
    pub evidence: Option<ConditionEvidence>,
    pub history_node_id: i32,
}

impl Default for PendingOccurrence {
    fn default() -> Self {
        PendingOccurrence {
            id: 0,
            from_resolution: 0,
            scheduled_tick: 0,
            tiebreak: 0.0,
            status: ResolutionStatus::Waiting,
            initiator: None,
            targets: Vec::new(),
            skeleton: None,
            resolved_tick: 0,
            cause_ids: Vec::new(),
            superseded_by: -1,
            closed_by: None,
            evidence: None,
            history_node_id: -1,
        }
    }
}

impl PendingOccurrence {
    #[must_use]
    pub fn is_terminal(&self) -> bool {
        self.status == ResolutionStatus::Triggered || self.status == ResolutionStatus::Cancelled
    }

    #[must_use]
    pub fn clone_pending(&self) -> Self {
        self.clone()
    }
}

/// 已发生事件(ADR-0006 D1 · append-only · 公理 5)。
///
/// 一旦落地即不可撤回。Initiator / Targets 是 `TargetHandle` 引用。
#[derive(Clone)]
pub struct OccurredEvent {
    pub id: i32,
    pub t_occur: i32,
    pub geo: Option<crate::events::skeleton::GeoRef>,
    pub secrecy: i32,
    pub level: i32,
    pub source: crate::core::enums::EventSource,
    pub causes: Vec<i32>,
    pub initiator: Option<TargetHandle>,
    pub targets: Vec<TargetHandle>,
    pub from_resolution: i32,
    pub resolved_tick: i32,
    pub event_type: Option<String>,
    pub description: Option<String>,
    pub history_node_id: i32,
}

impl Default for OccurredEvent {
    fn default() -> Self {
        OccurredEvent {
            id: 0,
            t_occur: 0,
            geo: None,
            secrecy: 0,
            level: 0,
            source: crate::core::enums::EventSource::Player,
            causes: Vec::new(),
            initiator: None,
            targets: Vec::new(),
            from_resolution: 0,
            resolved_tick: 0,
            event_type: None,
            description: None,
            history_node_id: -1,
        }
    }
}

impl OccurredEvent {
    /// 所有目标(引擎不再区分角色)。
    #[must_use]
    pub fn all_targets(&self) -> &[TargetHandle] {
        &self.targets
    }
}

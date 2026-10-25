//! `EventEngine.cs` + 三个展示接缝(`IEventClassifier` / `IInitiatorClassifier` /
//! `IEventFormatter`)移植 —— 栈一事件引擎。
//!
//! 职责(极简):
//!   1. `submit_resolution`:决议入史 + 创建计划态(含条件检查 + 配额闸门)
//!   2. `advance_to`:按 tick 推进到期计划 → 落地成 OccurredEvent
//!   3. `on_event_occurred`:事件落地通知
//!   4. 全部状态变迁写入 `WorldHistory`
//!
//! 不负责(已下沉调用方层 / 接缝):目标有效性评估、玩家确认/投票、
//! 检查点进度、二次确认、到期重算条件。

use std::rc::Rc;

use crate::core::condition_evaluator::{ConditionEvaluator, ConditionResult};
use crate::core::enums::EventSource;
use crate::core::target::TargetHandle;
use crate::error::{Shared, SimError};
use crate::events::pending::{OccurredEvent, PendingOccurrence};
use crate::events::skeleton::{Resolution, ResolutionOutcome, ResolutionStatus};
use crate::rng::SimRng;
use crate::world::world_history::WorldHistory;
use crate::world::world_state::WorldState;
use crate::world::world_state_reader::WorldStateReader;
use std::collections::BTreeMap;

// ============================================================================
// 展示接缝(C# IEventClassifier.cs / IInitiatorClassifier.cs / IEventFormatter.cs)
// ============================================================================

/// 事件原因分类接缝(**引擎侧语义 key → 落盘字符串的抽出**)。
///
/// 5+1 个语义 key 是引擎**机制**固定的状态变迁点 —— 让实现者**必须**覆盖
/// 这些方法而不是塞一字典,避免"忘配某 key → 默认 null → 历史出错"
/// (让错误写法做不到)。
pub trait EventClassifier {
    /// 决议被记录时(`ResolutionRecorded`)的落盘字符串。
    fn resolution_recorded(&self) -> String;
    /// 待定被撤销时(`PendingCancelled`)的落盘字符串。
    fn pending_cancelled(&self) -> String;
    /// 事件落地时的落盘字符串前缀(`"Occurred:"`)。引擎会把
    /// `ev.event_type` 拼接到返回值的后面。
    fn occurred_prefix(&self) -> String;
    /// 目标撤回进入玩家选择时(`TargetChoiceRequested`)的落盘字符串。
    fn target_choice_requested(&self) -> String;
    /// 决议被新决议取代时(`ResolutionSuperseded`)的落盘字符串。
    fn resolution_superseded(&self) -> String;
    /// 待定超期时(`PendingExpired`)的落盘字符串。
    fn pending_expired(&self) -> String;
}

/// [`EventClassifier`] 的引擎兜底实现。与 EventEngine 字面量 1:1 等价,
/// 保证现存世界史存档与回归断言零差异。
#[derive(Debug, Clone, Copy, Default)]
pub struct DefaultEventClassifier;

impl EventClassifier for DefaultEventClassifier {
    fn resolution_recorded(&self) -> String {
        "ResolutionRecorded".into()
    }
    fn pending_cancelled(&self) -> String {
        "PendingCancelled".into()
    }
    fn occurred_prefix(&self) -> String {
        "Occurred:".into()
    }
    fn target_choice_requested(&self) -> String {
        "TargetChoiceRequested".into()
    }
    fn resolution_superseded(&self) -> String {
        "ResolutionSuperseded".into()
    }
    fn pending_expired(&self) -> String {
        "PendingExpired".into()
    }
}

/// 发起人归并接缝(**引擎侧政治角色归并维度的抽出**)。
/// 归并维度完全交给调用方。引擎只要求返回非空 `EventSource`。
pub trait InitiatorClassifier {
    /// 把发起人引用归并到一个 `EventSource`。
    /// None 发起主体 = 系统引擎触发。
    fn classify(&self, initiator: Option<&TargetHandle>) -> EventSource;
}

/// [`InitiatorClassifier`] 的引擎兜底实现。与 C# 私有方法字节级等价:
/// * `None` → `SimEngineTrigger`
/// * `initiator.Id == "player"` → `Player`(机制中立字符串约定,调用方可重定义)
/// * 其余 → `WorldAutonomy`
#[derive(Debug, Clone, Copy, Default)]
pub struct DefaultInitiatorClassifier;

impl InitiatorClassifier for DefaultInitiatorClassifier {
    fn classify(&self, initiator: Option<&TargetHandle>) -> EventSource {
        let Some(initiator) = initiator else {
            return EventSource::SimEngineTrigger;
        };
        if initiator.id() == "player" {
            return EventSource::Player;
        }
        EventSource::WorldAutonomy
    }
}

/// 事件格式化接缝(**引擎侧展示职责的抽出**)。
pub trait EventFormatter {
    fn describe_resolution(&self, r: &Resolution) -> String;
    fn describe_occurred(&self, e: &OccurredEvent) -> String;
    fn build_occurred_changes(&self, e: &OccurredEvent) -> BTreeMap<String, String>;
    fn build_evidence_changes(&self, p: &PendingOccurrence) -> BTreeMap<String, String>;
}

/// [`EventFormatter`] 的引擎兜底实现(与 C# DefaultEventFormatter 等价)。
#[derive(Debug, Clone, Copy, Default)]
pub struct DefaultEventFormatter;

impl EventFormatter for DefaultEventFormatter {
    fn describe_resolution(&self, r: &Resolution) -> String {
        let mut sb = String::new();
        sb.push_str(&format!("决议#{} [{:?}]", r.id, r.outcome));
        if let Some(initiator) = &r.initiator {
            sb.push_str(&format!(" 发起={}", initiator.id()));
        }
        sb.push_str(&format!(" 决议=T{}", r.resolved_tick));
        sb.push_str(&format!(" 预定=T{}", r.scheduled_tick));
        if !r.targets.is_empty() {
            sb.push_str(" 目标=[");
            let ids: Vec<String> = r.targets.iter().map(|t| t.id().to_string()).collect();
            sb.push_str(&ids.join(", "));
            sb.push(']');
        }
        sb
    }

    fn describe_occurred(&self, e: &OccurredEvent) -> String {
        let mut sb = String::new();
        sb.push_str(&format!(
            "事件#{} [{}]",
            e.id,
            e.event_type.as_deref().unwrap_or("")
        ));
        if let Some(initiator) = &e.initiator {
            sb.push_str(&format!(" 发起={}", initiator.id()));
        }
        sb.push_str(&format!(" 发生=T{}", e.t_occur));
        sb.push_str(&format!(" (决议=T{})", e.resolved_tick));
        if !e.targets.is_empty() {
            sb.push_str(" 目标=[");
            let ids: Vec<String> = e.targets.iter().map(|t| t.id().to_string()).collect();
            sb.push_str(&ids.join(", "));
            sb.push(']');
        }
        sb
    }

    fn build_occurred_changes(&self, e: &OccurredEvent) -> BTreeMap<String, String> {
        let mut d = BTreeMap::new();
        d.insert("tOccur".to_string(), e.t_occur.to_string());
        d.insert("resolvedTick".to_string(), e.resolved_tick.to_string());
        d.insert(
            "leadTime".to_string(),
            (e.t_occur - e.resolved_tick).to_string(),
        );
        if let Some(initiator) = &e.initiator {
            d.insert("initiator".to_string(), initiator.id().to_string());
        }
        d.insert("targetCount".to_string(), e.targets.len().to_string());
        d
    }

    fn build_evidence_changes(&self, p: &PendingOccurrence) -> BTreeMap<String, String> {
        let mut d = BTreeMap::new();
        d.insert(
            "closedBy".to_string(),
            p.closed_by.clone().unwrap_or_default(),
        );
        if let Some(ev) = &p.evidence {
            d.insert(
                "evidence.conditionId".to_string(),
                ev.condition_id.clone().unwrap_or_default(),
            );
            d.insert(
                "evidence.expected".to_string(),
                ev.expected.clone().unwrap_or_default(),
            );
            d.insert(
                "evidence.actual".to_string(),
                ev.actual.clone().unwrap_or_default(),
            );
        }
        d
    }
}

// ============================================================================
// EventEngine
// ============================================================================

/// 事件落地回调句柄(C# `Action<OccurredEvent>` 的对应物)。
pub type OccurredCallback = Rc<std::cell::RefCell<dyn FnMut(&OccurredEvent)>>;

/// 事件引擎(2026-XX 抽象清理最终版)。
pub struct EventEngine {
    world: Shared<dyn WorldState>,
    history: Shared<WorldHistory>,
    evaluator: ConditionEvaluator,

    pending: Vec<PendingOccurrence>,
    occurred: Vec<OccurredEvent>,

    next_resolution_id: i32,
    next_pending_id: i32,
    next_occurred_id: i32,

    /// 展示职责接缝(决议/事件/进度的字符串与字典形状)。
    pub formatter: Rc<dyn EventFormatter>,
    /// 事件原因分类接缝(6 个语义 key → 落盘字符串)。
    pub classifier: Rc<dyn EventClassifier>,
    /// 发起人归并接缝(ITarget → EventSource)。
    pub initiator_classifier: Rc<dyn InitiatorClassifier>,
    /// 计划态数量上限(**默认 30 = `[GAME-TUNING-DEFAULT]`**,调用方装配时
    /// 应自行读入自己的调参并覆盖)。
    pub max_pending_per_faction: i32,
    /// 事件落地时通知外部(供 EventBus 接管;`PerceptionDecisionLoop` 装配)。
    on_event_occurred: Option<OccurredCallback>,
}

impl EventEngine {
    pub fn new(
        world: Shared<dyn WorldState>,
        history: Shared<WorldHistory>,
        reader: Rc<WorldStateReader>,
    ) -> Self {
        let evaluator = ConditionEvaluator::new(
            Rc::clone(&reader) as Rc<dyn crate::world::world_context::WorldContext>
        );
        EventEngine {
            world,
            history,
            evaluator,
            pending: Vec::new(),
            occurred: Vec::new(),
            next_resolution_id: 1,
            next_pending_id: 1,
            next_occurred_id: 1,
            formatter: Rc::new(DefaultEventFormatter),
            classifier: Rc::new(DefaultEventClassifier),
            initiator_classifier: Rc::new(DefaultInitiatorClassifier),
            max_pending_per_faction: 30,
            on_event_occurred: None,
        }
    }

    pub fn set_on_event_occurred(&mut self, callback: Option<OccurredCallback>) {
        self.on_event_occurred = callback;
    }

    /// 计划态只读视图。
    #[must_use]
    pub fn pending(&self) -> &[PendingOccurrence] {
        &self.pending
    }

    /// 已发生事件只读视图。
    #[must_use]
    pub fn occurred(&self) -> &[OccurredEvent] {
        &self.occurred
    }

    /// 未终结的计划态。
    #[must_use]
    pub fn in_flight(&self) -> Vec<&PendingOccurrence> {
        self.pending.iter().filter(|p| !p.is_terminal()).collect()
    }

    #[must_use]
    pub fn get_pending(&self, id: i32) -> Option<&PendingOccurrence> {
        self.pending.iter().find(|p| p.id == id)
    }

    // ====================================================================
    // 阶段 1 → 阶段 2:决议提交
    // ====================================================================

    /// 提交决议。产出计划态(可撤销)。
    ///
    /// 流程:
    ///   1. 决议入史("1.1 号定的")
    ///   2. 决议 Outcome != Passed → 不产出计划态(决议未通过)
    ///   3. 配额满则检查,无空位 → 不产出计划态
    ///   4. 条件检查(仅在 SubmitResolution 时刻;引擎不重算)
    ///   5. 产出计划态,挂上 CauseIds
    ///
    /// 与 C# 的差异:引擎回填 `r.id / r.status / r.closed_by / r.evidence /
    /// r.history_node_id` —— Rust 侧直接改调用方的 `&mut Resolution`,语义相同。
    pub fn submit_resolution(
        &mut self,
        r: &mut Resolution,
    ) -> Result<Option<PendingOccurrence>, SimError> {
        if r.id <= 0 {
            r.id = self.next_resolution_id;
            self.next_resolution_id += 1;
        } else if r.id >= self.next_resolution_id {
            self.next_resolution_id = r.id + 1;
        }

        // 决议入史
        r.history_node_id = self.record_history(
            r.resolved_tick,
            self.classifier.resolution_recorded(),
            self.formatter.describe_resolution(r),
            Some(r.causes.clone()),
            None,
        );

        // 未通过 → 不产出计划态
        if r.outcome != ResolutionOutcome::Passed {
            r.status = ResolutionStatus::Cancelled;
            r.closed_by = Some(format!("决议未通过: {:?}", r.outcome));
            self.record_history(
                r.resolved_tick,
                self.classifier.pending_cancelled(),
                format!(
                    "决议未通过，未生成计划: {}",
                    self.formatter.describe_resolution(r)
                ),
                Some(vec![r.history_node_id]),
                None,
            );
            return Ok(None);
        }

        // 配额闸门
        if self.count_in_flight_for(r.initiator.as_ref()) >= self.max_pending_per_faction {
            r.status = ResolutionStatus::Cancelled;
            r.closed_by = Some("计划态配额已满".into());
            self.record_history(
                r.resolved_tick,
                self.classifier.pending_cancelled(),
                format!(
                    "计划态配额已满，拒绝新计划: {}",
                    self.formatter.describe_resolution(r)
                ),
                Some(vec![r.history_node_id]),
                None,
            );
            return Ok(None);
        }

        // 条件检查(仅在 SubmitResolution 时刻)
        if let Some(conditions) = &r.conditions {
            if !conditions.conditions.is_empty() {
                let result = self.evaluator.evaluate(Some(conditions));
                if result.structurally_broken || !result.passed {
                    r.status = ResolutionStatus::Cancelled;
                    r.closed_by = Some(format!(
                        "决议条件不满足: {}",
                        result.failed_condition_id.as_deref().unwrap_or("<unknown>")
                    ));
                    r.evidence = Some(result.to_evidence());
                    self.record_history(
                        r.resolved_tick,
                        self.classifier.pending_cancelled(),
                        format!(
                            "决议条件不满足: {} · {}",
                            self.formatter.describe_resolution(r),
                            result.failed_condition_id.as_deref().unwrap_or("<unknown>")
                        ),
                        Some(vec![r.history_node_id]),
                        None,
                    );
                    return Ok(None);
                }
            }
        }

        let pending_id = self.next_pending_id;
        self.next_pending_id += 1;
        let mut cause_ids = r.causes.clone();
        cause_ids.push(r.history_node_id);
        let p = PendingOccurrence {
            id: pending_id,
            from_resolution: r.id,
            scheduled_tick: r.scheduled_tick,
            tiebreak: self.draw_tiebreak(pending_id),
            status: ResolutionStatus::Waiting,
            initiator: r.initiator.clone(),
            skeleton: r.skeleton.clone(),
            resolved_tick: r.resolved_tick,
            cause_ids,
            targets: r.targets.clone(),
            ..PendingOccurrence::default()
        };

        self.pending.push(p.clone());
        Ok(Some(p))
    }

    /// 同一 tick 到期计划的处理序(2026-XX 简化 · 仅 2+1 键):
    /// ScheduledTick 升序 → Tiebreak 升序(同种子可复现) → Id 升序(兜底全序)。
    fn compare_pending_stable(a: &PendingOccurrence, b: &PendingOccurrence) -> std::cmp::Ordering {
        a.scheduled_tick
            .cmp(&b.scheduled_tick)
            .then_with(|| a.tiebreak.total_cmp(&b.tiebreak))
            .then_with(|| a.id.cmp(&b.id))
    }

    /// 按 `tiebreak.<pendingId>` 域流取同一 tick 排序键(ADR-0001 D2 分域流)。
    fn draw_tiebreak(&self, pending_id: i32) -> f32 {
        let seed = self.world.borrow().seed();
        SimRng::new(seed, Some(&format!("tiebreak.{pending_id}"))).next_float(0.0, 1.0)
    }

    // ====================================================================
    // 按 tick 推进
    // ====================================================================

    /// 推进到指定 tick。处理所有到期事项。
    pub fn advance_to(&mut self, tick: i32) -> Result<Vec<OccurredEvent>, SimError> {
        let mut produced = Vec::new();

        let mut due: Vec<usize> = self
            .pending
            .iter()
            .enumerate()
            .filter(|(_, p)| !p.is_terminal() && p.scheduled_tick <= tick)
            .map(|(i, _)| i)
            .collect();

        // 稳定序:scheduledTick → tiebreak → id(索引按比较键排序)
        due.sort_by(|&a, &b| Self::compare_pending_stable(&self.pending[a], &self.pending[b]));

        for &i in &due {
            // due 里的计划互不重叠;逐个终结(需要 &mut)
            let ev = self.trigger_pending(i, tick)?;
            if let Some(ev) = ev {
                produced.push(ev);
            }
        }

        Ok(produced)
    }

    // ====================================================================
    // 终结动作
    // ====================================================================

    /// 落地:Pending → Occurred,写入世界史。
    fn trigger_pending(
        &mut self,
        index: usize,
        tick: i32,
    ) -> Result<Option<OccurredEvent>, SimError> {
        let p = &self.pending[index];
        if p.is_terminal() {
            return Ok(None);
        }

        let event_type = match &p.skeleton {
            Some(s) => s.event_type.clone(),
            None => Some("Unknown".to_string()),
        };
        let ev = OccurredEvent {
            id: self.next_occurred_id,
            t_occur: tick,
            geo: p.skeleton.as_ref().and_then(|s| s.geo.clone()),
            secrecy: p.skeleton.as_ref().map_or(0, |s| s.secrecy),
            level: p.skeleton.as_ref().map_or(0, |s| s.level),
            source: self.initiator_classifier.classify(p.initiator.as_ref()),
            causes: p.cause_ids.clone(),
            initiator: p.initiator.clone(),
            from_resolution: p.from_resolution,
            resolved_tick: p.resolved_tick,
            event_type,
            description: p.skeleton.as_ref().and_then(|s| s.description.clone()),
            targets: p.targets.clone(),
            history_node_id: -1,
        };
        self.next_occurred_id += 1;

        let history_node_id = self.record_history(
            tick,
            format!(
                "{}{}",
                self.classifier.occurred_prefix(),
                ev.event_type.as_deref().unwrap_or("")
            ),
            self.formatter.describe_occurred(&ev),
            Some(ev.causes.clone()),
            Some(self.formatter.build_occurred_changes(&ev)),
        );

        let p = &mut self.pending[index];
        p.status = ResolutionStatus::Triggered;
        p.closed_by = Some(format!("Triggered at tick {tick}"));
        p.history_node_id = history_node_id;

        let mut ev = ev;
        ev.history_node_id = history_node_id;
        self.occurred.push(ev.clone());

        if let Some(callback) = &self.on_event_occurred {
            callback.borrow_mut()(&ev);
        }
        Ok(Some(ev))
    }

    /// 撤销:写入 PendingCancelled。
    ///
    /// # Errors
    /// 计划不存在(`SimError::Configuration`)。
    pub fn cancel_pending(
        &mut self,
        pending_id: i32,
        tick: i32,
        reason: Option<String>,
        result: Option<&ConditionResult>,
    ) -> Result<(), SimError> {
        let Some(index) = self.pending.iter().position(|p| p.id == pending_id) else {
            return Err(SimError::Configuration(format!(
                "CancelPending: unknown pending id {pending_id}"
            )));
        };
        let p = &mut self.pending[index];
        if p.is_terminal() {
            return Ok(());
        }

        p.status = ResolutionStatus::Cancelled;
        p.closed_by = reason;
        if let Some(result) = result {
            p.evidence = Some(result.to_evidence());
        }

        let cause_ids = self.pending[index].cause_ids.clone();
        let closed_by = self.pending[index].closed_by.clone();
        self.record_history(
            tick,
            self.classifier.pending_cancelled(),
            format!("计划 #{pending_id} 撤销: {}", closed_by.unwrap_or_default()),
            Some(cause_ids),
            Some(self.formatter.build_evidence_changes(&self.pending[index])),
        );
        Ok(())
    }

    /// 超期:写入 PendingExpired。
    ///
    /// # Errors
    /// 计划不存在(`SimError::Configuration`)。
    pub fn expire_pending(
        &mut self,
        pending_id: i32,
        tick: i32,
        reason: Option<String>,
    ) -> Result<(), SimError> {
        let Some(index) = self.pending.iter().position(|p| p.id == pending_id) else {
            return Err(SimError::Configuration(format!(
                "ExpirePending: unknown pending id {pending_id}"
            )));
        };
        let p = &mut self.pending[index];
        if p.is_terminal() {
            return Ok(());
        }

        p.status = ResolutionStatus::Cancelled;
        p.closed_by = Some(reason.unwrap_or_else(|| "超期".into()));

        let cause_ids = p.cause_ids.clone();
        let closed_by = p.closed_by.clone();
        let evidence_changes = self.formatter.build_evidence_changes(p);
        self.record_history(
            tick,
            self.classifier.pending_expired(),
            format!("计划 #{pending_id} 超期: {}", closed_by.unwrap_or_default()),
            Some(cause_ids),
            Some(evidence_changes),
        );
        Ok(())
    }

    // ====================================================================
    // 世界史写入(承 ADR-0004)
    // ====================================================================

    fn record_history(
        &self,
        tick: i32,
        event_type: String,
        description: String,
        cause_ids: Option<Vec<i32>>,
        state_changes: Option<BTreeMap<String, String>>,
    ) -> i32 {
        let node = self.history.borrow_mut().record_event(
            tick,
            event_type,
            description,
            cause_ids,
            state_changes,
        );
        node.id
    }

    // ====================================================================
    // 辅助
    // ====================================================================

    fn count_in_flight_for(&self, initiator: Option<&TargetHandle>) -> i32 {
        let Some(initiator) = initiator else { return 0 };
        let mut n = 0;
        for p in &self.pending {
            if p.is_terminal() {
                continue;
            }
            let Some(p_initiator) = &p.initiator else {
                continue;
            };
            if p_initiator.id() == initiator.id() {
                n += 1;
            }
        }
        n
    }
}

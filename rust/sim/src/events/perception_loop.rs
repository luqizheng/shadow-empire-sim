//! `PerceptionDecisionLoop.cs` 移植 —— 感知-决策闭环
//! (ADR-0005 D8 双相位 tick + ADR-0006 D1/D7)。
//!
//! 它补的是哪一段:在它出现之前,EventEngine 只到 OccurredEvent + 一个
//! 无人订阅的回调就断了 —— "事件发生"与"主体因此做决策"之间没有桥。
//! 本类就是那座桥:
//!
//! ```text
//!   事件落地 ──▶ Message ──▶ 按 tick 投递 ──▶ Agent::on_perception
//!                     (相位 1 · 感知)
//!                                              │
//!                                              ▼
//!   EventEngine::submit_resolution ◀── 决议 ◀── Agent::tick_intent
//!                     (相位 2 · 意图)              │
//!                                              ▼
//!                                        新事件落地 ──▶ 回到起点(闭环)
//! ```
//!
//! 接线方式:构造时把 `EventEngine` 的 on_event_occurred 接到
//! `MessageBus::publish`,于是"事件落地"自动产生消息 —— 这才是 ADR-0006 D1
//! 「传播不再有第二条路径」的机械保证。**每个 EventEngine 只应装配一个本类
//! 实例**(重复装配会重复入队,由 `WorldHistory::record_message` 的重复键
//! 检查报错拦下)。

use std::cell::RefCell;
use std::rc::Rc;

use crate::error::{Shared, SimError};
use crate::events::bus::MessageBus;
use crate::events::engine::EventEngine;
use crate::events::pending::OccurredEvent;

/// 一次双相位 tick 的结果(供断言与 UI 取数)。
#[derive(Debug, Clone, Copy, Default)]
pub struct PerceptionDecisionResult {
    pub tick: i32,
    /// 相位 1 交付的消息条数。
    pub delivered: i32,
    /// 相位 2 被调用的主体数。
    pub agents_ticked: i32,
    /// 本次 tick 中新落地的事件数(含相位 2 决策诱发的事件)。
    pub events_occurred: i32,
}

impl std::fmt::Display for PerceptionDecisionResult {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(
            f,
            "T{} 投递={} 主体={} 新事件={}",
            self.tick, self.delivered, self.agents_ticked, self.events_occurred
        )
    }
}

/// 感知-决策闭环。
pub struct PerceptionDecisionLoop {
    engine: Shared<EventEngine>,
    bus: Shared<MessageBus>,
}

impl PerceptionDecisionLoop {
    /// 装配:把 EventEngine 的 on_event_occurred 接到 MessageBus.publish。
    pub fn new(engine: Shared<EventEngine>, bus: Shared<MessageBus>) -> Self {
        let bus_handle = Rc::clone(&bus);
        let callback: crate::events::engine::OccurredCallback =
            Rc::new(RefCell::new(move |ev: &OccurredEvent| {
                // C# 语义:publish 的错误(重复入队)以异常向上传播使 tick 崩溃;
                // Rust 回调签名不携带 Result → 响亮 panic(不静默降级)。
                if let Err(err) = bus_handle.borrow_mut().publish(ev) {
                    panic!("MessageBus::publish failed (C# 语义:异常向上传播): {err}");
                }
            }));
        engine.borrow_mut().set_on_event_occurred(Some(callback));
        PerceptionDecisionLoop { engine, bus }
    }

    pub fn engine(&self) -> &Shared<EventEngine> {
        &self.engine
    }

    pub fn bus(&self) -> &Shared<MessageBus> {
        &self.bus
    }

    /// 推进到指定 tick:先让到期计划落地(产生事件 + 消息),再跑双相位 tick。
    ///
    /// 顺序很关键:`advance_to` 落地的事件会立即入投递;若其延迟为 0
    /// (亲见 / 同城),同一 tick 的相位 1 就能把它交到主体手上 ——
    /// 这就是 S-D-01「势力层立刻知道」的机械形态。
    pub fn advance_to(&self, tick: i32) -> Result<PerceptionDecisionResult, SimError> {
        self.engine.borrow_mut().advance_to(tick)?;
        self.tick_to(tick)
    }

    /// 双相位 tick(ADR-0005 D8):
    /// 相位 1 感知(投递到期消息)→ 相位 2 意图(各主体产出决议)。
    ///
    /// 相位 2 中主体通过 `EventEngine::submit_resolution` 提交决议,
    /// 该决议按 ADR-0008 变成计划态;它在未来的某个 tick 到期时落地成新事件,
    /// 再经本循环回到相位 1 —— 闭环由此合上。
    pub fn tick_to(&self, tick: i32) -> Result<PerceptionDecisionResult, SimError> {
        let occurred_before = self.engine.borrow().occurred().len();

        // ---- 相位 1 · 感知(ADR-0006 D2/D8)----
        let delivered = self.bus.borrow().deliver_due(tick)?;

        // ---- 相位 2 · 意图(ADR-0005 D8)----
        // 先取自有快照(主体回调可能写回 bus/engine,不能持有借用了它们)
        let ordered: Vec<Option<crate::decision::agent::AgentHandle>> = self
            .bus
            .borrow()
            .listeners_in_stable_order()
            .into_iter()
            .map(|l| l.agent.clone())
            .collect();

        let mut ticked = 0;
        for agent in ordered.into_iter().flatten() {
            // 先告知真实绝对 tick(可选 on_tick · 默认无操作),再进入意图相位
            agent.borrow_mut().on_tick(tick);
            agent.borrow_mut().tick_intent(tick);
            ticked += 1;
        }

        Ok(PerceptionDecisionResult {
            tick,
            delivered,
            agents_ticked: ticked,
            events_occurred: (self.engine.borrow().occurred().len() - occurred_before) as i32,
        })
    }
}

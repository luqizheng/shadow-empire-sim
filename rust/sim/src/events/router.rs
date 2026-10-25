//! `EventRouter.cs` 移植 —— 事件路由与取消传播(栈二)。
//!
//! 关键不变量:
//!   1. Send → 写 MessageIssuedFact 到世界史 + 入 InFlightQueue(唯一入口)。
//!   2. Cancel → 写 MessageCancelledFact 到世界史,**不删**原消息。
//!   3. 取消不存在的消息 → 报错(不静默)。
//!   4. 路由判定走注入的 RoutePlanner,引擎不写任何游戏规则。

use std::rc::Rc;

use crate::error::SimError;
use crate::events::envelope::{MessageEnvelope, MessageId, PayloadRef, TrustLevel};
use crate::events::routing::{InFlightQueue, RoutePlanner};
use crate::world::fact::{CauseRef, MessageCancelledFact, MessageIssuedFact};
use crate::world::sim_world::SharedSimWorld;

/// 事件路由器(ADR-0009 D6)。
///
/// 发消息 = ① 问调用方路由 ② 写世界史 ③ 入在途队列。
/// 取消 = ① 写取消事实 ②(原消息留在世界史,Pull 时被过滤)。
pub struct EventRouter {
    world: SharedSimWorld,
    in_flight: InFlightQueue,
    planner: Rc<dyn RoutePlanner>,
    world_seed: i32,
    msg_seq: i32,
}

impl EventRouter {
    pub fn new(
        world: SharedSimWorld,
        in_flight: InFlightQueue,
        planner: Rc<dyn RoutePlanner>,
        world_seed: i32,
    ) -> Self {
        EventRouter {
            world,
            in_flight,
            planner,
            world_seed,
            msg_seq: 0,
        }
    }

    pub fn in_flight(&self) -> &InFlightQueue {
        &self.in_flight
    }

    pub fn in_flight_mut(&mut self) -> &mut InFlightQueue {
        &mut self.in_flight
    }

    /// 本 tick 已发消息数(用于 seq 派生的诊断)。
    #[must_use]
    pub fn sent_this_tick(&self) -> i32 {
        self.msg_seq
    }

    /// tick 切换时重置 seq(id 派生需要)。
    ///
    /// # Errors
    /// tick 与 world.CurrentTick 不一致(`SimError::Configuration`)。
    pub fn begin_tick(&mut self, tick: i32) -> Result<(), SimError> {
        let current = self.world.borrow().current_tick();
        if tick != current {
            return Err(SimError::Configuration(format!(
                "EventRouter.BeginTick({tick}) != world.CurrentTick({current})"
            )));
        }
        self.msg_seq = 0;
        Ok(())
    }

    /// 发一条消息 —— 问调用方路由后,给每个收件人建一份副本。
    ///
    /// # Errors
    /// planner 返回空收件人 / 重复收件人 / ArrivesAt < IssuedAt
    /// (C# 均抛 `SimConfigurationException`)。
    pub fn send(
        &mut self,
        from: i32,
        kind: impl Into<String>,
        payload: PayloadRef,
        trust: TrustLevel,
        cause: CauseRef,
    ) -> Result<Vec<Rc<MessageEnvelope>>, SimError> {
        let kind = kind.into();
        let (view, issued_at) = {
            let mut w = self.world.borrow_mut();
            (w.view(), w.current_tick())
        };
        let id = MessageId::new_id(self.world_seed, issued_at, self.msg_seq)?;

        // 先用一个"未定收件人"的信封问路由
        let probe = MessageEnvelope::new(
            id,
            from,
            0,
            kind.clone(),
            payload.clone(),
            issued_at,
            issued_at,
            trust,
            cause,
        )?;

        let recipients = self.planner.decide(&probe, &view);
        if recipients.is_empty() {
            // 不静默:没有收件人是配置问题
            return Err(SimError::Configuration(format!(
                "IRoutePlanner returned no recipients for kind='{kind}' from agent {from}"
            )));
        }

        // 稳定排序:按 (to asc, arrivesAt asc, trust asc) —— 不依赖调用方返回顺序
        let mut sorted = recipients;
        sorted.sort_by_key(|r| (r.to, r.arrives_at, r.trust));

        let mut issued = Vec::with_capacity(sorted.len());

        // 重复收件人检查(同一 tick 同一消息不应投给同一人两次)
        let mut prev_to = i32::MIN;
        for r in sorted {
            if r.to == prev_to {
                return Err(SimError::Configuration(format!(
                    "IRoutePlanner returned duplicate recipient agent {}",
                    r.to
                )));
            }
            prev_to = r.to;

            if r.arrives_at < issued_at {
                return Err(SimError::Configuration(format!(
                    "IRoutePlanner returned ArrivesAt({}) < IssuedAt({})",
                    r.arrives_at, issued_at
                )));
            }

            // 每个收件人一份独立信封(同 MessageId —— 副本语义由 InFlightQueue 承载)
            let env = MessageEnvelope::new(
                id,
                from,
                r.to,
                kind.clone(),
                payload.clone(),
                issued_at,
                r.arrives_at,
                r.trust,
                cause,
            )?;
            let env = Rc::new(env);

            // ① 写世界史
            let fact_id = self.world.borrow_mut().next_fact_id();
            self.world.borrow_mut().append(Rc::new(MessageIssuedFact {
                id: fact_id,
                at: issued_at,
                cause,
                message_id: id,
                from,
                to: r.to,
                arrives_at: r.arrives_at,
            }))?;

            // ② 入在途队列
            self.in_flight.append(Rc::clone(&env))?;
            issued.push(env);
        }

        self.msg_seq += 1;
        Ok(issued)
    }

    /// 取消一条在途消息(撤回/拦截)。
    ///
    /// **不删除原消息** —— 写一条 MessageCancelledFact 作为新事实;
    /// 原消息仍可按 id 查到(审计),但 Pull 时不再投递。
    ///
    /// # Errors
    /// 取消不存在的消息 / 已取消的消息。
    pub fn cancel(
        &mut self,
        id: MessageId,
        reason: Option<String>,
        cause: CauseRef,
    ) -> Result<(), SimError> {
        if self.in_flight.try_get(id).is_none() {
            return Err(SimError::Configuration(format!(
                "Cannot cancel unknown message: {id}"
            )));
        }

        if self.world.borrow().is_cancelled(id) {
            return Err(SimError::Configuration(format!(
                "Message already cancelled: {id}"
            )));
        }

        let (fact_id, current_tick) = {
            let mut w = self.world.borrow_mut();
            (w.next_fact_id(), w.current_tick())
        };
        self.world
            .borrow_mut()
            .append(Rc::new(MessageCancelledFact {
                id: fact_id,
                at: current_tick,
                cause,
                message_id: id,
                reason,
            }))?;
        Ok(())
    }

    /// 拉取某主体本 tick 应投递的消息(稳定排序)。
    ///
    /// **先记账再交付**(与 MessageBus.deliver_due 同构):取出后立刻把每份
    /// 副本写进投递台账,再交给调用方。顺序反了会出事 —— 若先交付、回调
    /// 中途抛错,重跑时同一 tick 会把同一份副本再交一次,主体就重复感知了。
    /// 「至多一次」是可复现性的前提,不是优化。
    #[must_use]
    pub fn deliver(&mut self, recipient: i32, at: i32) -> Vec<Rc<MessageEnvelope>> {
        let due = self.in_flight.pull(recipient, at);
        for env in &due {
            self.in_flight.record_delivered(env);
        }
        due
    }
}

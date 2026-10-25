//! `MessageBus.cs` 移植 —— 事件总线(栈一 · ADR-0006 D1/D4/D7/D8)。
//!
//! 职责:
//!   1. 事件落地 → 为每个可见 listener 生成一条 Message(D1 事件/消息分离)
//!   2. 入队判定 `tier ≥ secrecy` + 自涉豁免(D4)
//!   3. 延迟 / 保真度一律查表(D3,禁解析式)
//!   4. 入队即写世界史(D7,在途 = 投影)
//!   5. 按 tick 投递,稳定序出队(D8)

use std::collections::HashMap;
use std::rc::Rc;

use crate::compat::ordinal_cmp;
use crate::decision::agent::{AgentHandle, PerceptionBody, PerceptionEvent};
use crate::error::{Shared, SimError};
use crate::events::delivery::{
    DeliveryChannel, DeliveryTable, ListenerTier, Message, MessageRouting,
};
use crate::events::pending::OccurredEvent;
use crate::rng::SimRng;
use crate::world::world_history::WorldHistory;

/// 一个 listener 的登记项(ADR-0006 D4/D12)。
///
/// 为什么 tier 在登记项上而不是 IAgent 上:渗透度是"这条投递通道的档位",
/// 属投递层属性;而 `Agent` 是决策主体契约(ADR-0005 D1)。
pub struct ListenerRegistration {
    /// 机制中立的 listener 标识(`Target` · 抽象清理后统一)。
    pub listener: Rc<dyn crate::core::target::Target>,
    pub tier: ListenerTier,
    /// 该 listener 的决策主体。None = 只登记可见性、不接投递(如纯观察者)。
    pub agent: Option<AgentHandle>,
}

/// 事件总线(ADR-0006 D1/D4/D7/D8)。
pub struct MessageBus {
    history: Shared<WorldHistory>,
    table: Rc<DeliveryTable>,
    routing: Rc<dyn MessageRouting>,
    world_seed: i32,

    listeners: Vec<ListenerRegistration>,

    /// 每个 listener 一个持久的投递抖动流(ADR-0006 D8 · 域名 `deliver.<listenerId>`)。
    /// **必须持久**:每次调用新建会从同一初值开始,抖动恒等。
    deliver_streams: HashMap<String, SimRng>,

    /// 已发布事件的本场缓存 —— 仅为把 OccurredEvent 交给 listener 时取内容用。
    /// 注意:**不是队列状态**(队列是 WorldHistory 的投影,见 D7)。
    published_events: HashMap<i32, OccurredEvent>,
}

impl MessageBus {
    pub fn new(
        history: Shared<WorldHistory>,
        table: Rc<DeliveryTable>,
        routing: Rc<dyn MessageRouting>,
        world_seed: i32,
    ) -> Self {
        MessageBus {
            history,
            table,
            routing,
            world_seed,
            listeners: Vec::new(),
            deliver_streams: HashMap::new(),
            published_events: HashMap::new(),
        }
    }

    // ====================================================================
    // 登记
    // ====================================================================

    /// 登记项(史内序;稳定序见 `listeners_in_stable_order`)。
    #[must_use]
    pub fn listeners(&self) -> &[ListenerRegistration] {
        &self.listeners
    }

    /// 登记一个 listener(按 Target 接口)。
    /// 同一 id 重复登记 = 调用方 bug,报错不静默覆盖。
    ///
    /// # Errors
    /// listener.Id 为空 / 重复登记(硬约束 5)。
    pub fn register(
        &mut self,
        listener: Rc<dyn crate::core::target::Target>,
        tier: ListenerTier,
        agent: Option<AgentHandle>,
    ) -> Result<(), SimError> {
        if listener.id().is_empty() {
            return Err(SimError::InvalidArgument(
                "listener.Id 不得为空（ADR-0006 D1）".into(),
            ));
        }
        if self.find(listener.id()).is_some() {
            return Err(SimError::Configuration(format!(
                "重复登记 listener：{}（ADR-0006 D12：一主体一 listener）",
                listener.id()
            )));
        }
        self.listeners.push(ListenerRegistration {
            listener,
            tier,
            agent,
        });
        Ok(())
    }

    #[must_use]
    pub fn find(&self, listener_id: &str) -> Option<&ListenerRegistration> {
        self.listeners
            .iter()
            .find(|l| l.listener.id() == listener_id)
    }

    /// 按 listener.Id **字符串序**返回登记项 —— 与注册顺序无关(ADR-0006 D8)。
    /// 供双相位 tick 的第 2 相位迭代用(ADR-0005 D8)。
    #[must_use]
    pub fn listeners_in_stable_order(&self) -> Vec<&ListenerRegistration> {
        let mut list: Vec<&ListenerRegistration> = self.listeners.iter().collect();
        list.sort_by(|a, b| ordinal_cmp(a.listener.id(), b.listener.id()));
        list
    }

    // ====================================================================
    // 第 1 段 · 入队(事件落地时调用)
    // ====================================================================

    /// 事件落地 → 为每个可见 listener 生成一条消息并入史(ADR-0006 D1/D4/D7/D8)。
    ///
    /// 入队判定(D4):`listenerTier ≥ event.secrecy`;
    /// 例外:发起者无条件入队(自涉豁免)—— "我做的事我不用等报纸"。
    ///
    /// 一条事件对 5 档听众产生至多 5 条 Message,各自 tArrive 与 fidelity 独立。
    /// 这是"信息残缺"(P1)的物理基础。
    ///
    /// # Errors
    /// 重复入队(同一事件同一 listener)→ `SimError::Configuration`。
    pub fn publish(&mut self, ev: &OccurredEvent) -> Result<Vec<Message>, SimError> {
        self.published_events.insert(ev.id, ev.clone());

        let mut produced = Vec::new();

        // 稳定序迭代:与注册顺序无关(D8)。
        // 取自有数据快照(避免在 &mut self 期间持有 listeners 借用)。
        let ordered: Vec<(String, ListenerTier, Option<AgentHandle>)> = self
            .listeners_in_stable_order()
            .into_iter()
            .map(|l| (l.listener.id().to_string(), l.tier, l.agent.clone()))
            .collect();

        for (listener_id, tier, _agent) in &ordered {
            // D4 自涉豁免:发起者无条件入队
            let self_involved = ev
                .initiator
                .as_ref()
                .is_some_and(|i| i.id() == listener_id.as_str());

            // D4 入队判定
            if !self_involved && (*tier as i32) < ev.secrecy {
                continue;
            }

            // D3 渠道路由(游戏层策略)——None = 该渠道不可达,本消息不投递
            let Some(channel) = self.routing.channel_for(ev, Some(listener_id), *tier) else {
                continue;
            };

            let msg = self.build_message(ev, listener_id, *tier, channel)?;
            self.history.borrow_mut().record_message(msg.clone())?;
            produced.push(msg);
        }

        Ok(produced)
    }

    fn build_message(
        &mut self,
        ev: &OccurredEvent,
        listener_id: &str,
        tier: ListenerTier,
        channel: DeliveryChannel,
    ) -> Result<Message, SimError> {
        let rule = self.table.get(channel)?.clone();

        // 延迟抖动:deliver.<listenerId> 域(NextInt 为半开区间 [min,max),故上界 +1)
        let rng = self.deliver_stream(listener_id);
        let base_delay = rng.next_int(rule.delay_min_ticks, rule.delay_max_ticks + 1);

        // D3:delay = delayBase[渠道] × (1 + secrecySlowdown[secrecy])
        // f64::round = 四舍五入远离零(MidpointRounding.AwayFromZero 同语义)
        let mut delay = (f64::from(base_delay) * self.table.secrecy_delay_multiplier(ev.secrecy))
            .round() as i32;
        if delay < 0 {
            delay = 0;
        }

        // D3:fidelity = fidelityBase[渠道] × listenerDecay[听众档]
        // D3:fidelity = fidelityBase[渠道] × listenerDecay[听众档],夹取到 [0,1]
        let fidelity =
            (rule.fidelity_base * self.table.tier_fidelity_multiplier(tier)).clamp(0.0, 1.0);

        Ok(Message {
            event_id: ev.id,
            listener_id: listener_id.to_string(),
            t_occur: ev.t_occur,
            t_arrive: ev.t_occur + delay,
            fidelity,
            channel,
        })
    }

    fn deliver_stream(&mut self, listener_id: &str) -> &mut SimRng {
        self.deliver_streams
            .entry(listener_id.to_string())
            .or_insert_with(|| {
                SimRng::new(self.world_seed, Some(&format!("deliver.{listener_id}")))
            })
    }

    // ====================================================================
    // 第 2 段 · 投递(按 tick 推进时调用 · ADR-0005 D8 相位 1)
    // ====================================================================

    /// 把 `tArrive ≤ tick` 且未投递的消息交到 listener 手上,返回投递条数。
    ///
    /// 出队顺序 = `(tArrive, listenerId 序数, eventId)` 稳定序(D8),
    /// 由 `WorldHistory::due_messages` 保证。
    ///
    /// **先记账再交付**:投递台账先追加,再调用 `Agent::on_perception`。
    /// 理由 = 保证"至多一次"的可复现性(若反序且回调 panic,重跑会重复投递)。
    /// listener 已注销(找不到登记项)时仍记账 —— 否则该消息会被
    /// `WorldHistory::due_messages` 永久返回,形成死循环。
    ///
    /// 注意:回调期间本 bus 处于共享借用 —— 主体回调里**不得**再入本 bus
    /// (与 C# 重入约束同语义;主体的决策入口是 EventEngine)。
    pub fn deliver_due(&self, tick: i32) -> Result<i32, SimError> {
        let due = self.history.borrow().due_messages(tick);
        let mut delivered = 0;

        for msg in &due {
            // 投递本身是世界史事实(D7 · append-only)
            self.history.borrow_mut().record_message_delivered(
                msg.event_id,
                &msg.listener_id,
                tick,
            );
            delivered += 1;

            let listener = self.find(&msg.listener_id);
            let Some(agent) = listener.and_then(|l| l.agent.clone()) else {
                continue;
            };

            let ev = self.published_events.get(&msg.event_id);

            // 事件未发布过时 `event` 为 None(对齐 C# `Payload` 可为 null)
            let body = PerceptionBody::Occurred { event: ev, copy: msg };
            agent.borrow_mut().on_perception(&PerceptionEvent { tick, body });
        }

        Ok(delivered)
    }

    // ====================================================================
    // 只读查询(全部是 WorldHistory 的投影 · D7)
    // ====================================================================

    /// 在途消息(已发生、未抵达)—— "消息在路上"(D7)。
    #[must_use]
    pub fn in_flight(&self, tick: i32) -> Vec<Message> {
        self.history.borrow().in_flight_messages(tick)
    }

    /// 某 listener 在途 / 已投递的完整消息视图(供漏报可见 D11 与 UI)。
    #[must_use]
    pub fn messages_for(&self, listener_id: &str) -> Vec<Message> {
        // (C# 签名带 tick 参数但实现未使用;Rust 侧去掉死参数。)
        self.history
            .borrow()
            .get_all_messages()
            .into_iter()
            .filter(|m| m.listener_id == listener_id)
            .collect()
    }
}

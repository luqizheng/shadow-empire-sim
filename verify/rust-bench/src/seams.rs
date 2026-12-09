//! 调用方侧接缝实现 —— 对应 C# 侧 `Seams.cs` 的逐件镜像。
//!
//! 引擎不给默认实现(硬约束 4 / S-1 / S-3),栈二的每一个接缝都由**本基准
//! 自己**提供。形状照抄 `docs/engine/seams.md` §4.1 与活体参考
//! `verify/ShadowEmpire.WarCore/Battle.rs` 装配。
//!
//! 两条自律(与 C# 侧相同):
//!   1. 一切随机走 `SimRng`(硬约束 2),流在装配期一次建好、长期持有;
//!   2. 接缝内不引入多余分配 —— 引擎 API 契约本身要求的分配
//!      (`decide` 返回 `Vec`、`schema` 字符串按值传递)一个不少,
//!      那是被测对象的一部分,原样保留。
//!
//! 注:C# `BenchResolver` 直接 downcast `(BenchUnit)target`;Rust `Target`
//! 契约只有 `id()`,本侧改用「解析 id → 查自己的 units 表」——句柄仍是
//! 同一个 `Rc<BenchUnit>`,语义等价,引擎零改动。

use std::cell::{Cell, RefCell};
use std::rc::Rc;

use shadow_empire_sim::core::enums::EventSource;
use shadow_empire_sim::core::impact_pipeline::{
    ActionTranslator, ImpactResolver, TargetLookup,
};
use shadow_empire_sim::core::impact_types::{ImpactEvent, ImpactResult};
use shadow_empire_sim::core::sim_loop::StrategicCadence;
use shadow_empire_sim::core::target::Target;
use shadow_empire_sim::decision::action_submitter::ResolvedAction;
use shadow_empire_sim::decision::agent::{
    Agent, BehaviorCatalog, PerceptionBody, PerceptionEvent,
};
use shadow_empire_sim::decision::ai_driver::AiDriver;
use shadow_empire_sim::decision::registry::AgentRegistry;
use shadow_empire_sim::error::SimError;
use shadow_empire_sim::events::envelope::{MessageEnvelope, PayloadRef, TrustLevel};
use shadow_empire_sim::events::perception::PerceptionView;
use shadow_empire_sim::events::routing::{RoutePlanner, RoutedRecipient};
use shadow_empire_sim::rng::SimRng;
use shadow_empire_sim::world::sim_world::WorldView;

/// 基准动作 schema(调用方词汇,引擎不解析)。
pub const SCHEMA_WORK: &str = "bench.work";
/// 消息种类(调用方词汇)。
pub const MESSAGE_KIND: &str = "bench.contact";

// ====================================================================
// 主体与目标
// ====================================================================

/// 主体(行为切面)。决策走 [`BenchDriver`](AiDriver,SimLoop 阶段③),
/// `on_perception` 由**调用方**在路由投递后喂入(与 WarCore 装配同形)。
pub struct BenchAgent {
    id: i32,
    catalog: BehaviorCatalog,
    /// 分域流,装配期一次建好、长期持有(重建即破坏可复现性)。
    /// 本基准的主体自身不消耗熵;保留它以满足主体契约与 C# 侧镜像。
    rng: SimRng,
    /// 累计收到的投递副本数(路由阶段的正确性对照计数)。
    perceptions: Cell<u64>,
}

impl BenchAgent {
    pub fn new(id: i32, world_seed: i32) -> Rc<RefCell<Self>> {
        let mut catalog = BehaviorCatalog::default();
        catalog.add();
        Rc::new(RefCell::new(BenchAgent {
            id,
            catalog,
            rng: SimRng::new(world_seed, Some(&format!("agent.{id}.impact"))),
            perceptions: Cell::new(0),
        }))
    }

    /// 累计投递副本数。
    #[must_use]
    pub fn perceptions(&self) -> u64 {
        self.perceptions.get()
    }
}

impl Agent for BenchAgent {
    fn id(&self) -> i32 {
        self.id
    }
    fn catalog(&self) -> &BehaviorCatalog {
        &self.catalog
    }
    fn rng_stream(&self) -> &SimRng {
        &self.rng
    }
    fn on_perception(&mut self, evt: &PerceptionEvent) {
        if let PerceptionBody::Envelope(_) = evt.body {
            self.perceptions.set(self.perceptions.get() + 1);
        }
    }
    fn tick_intent(&mut self, _tick: i32) {
        // 决策由 AiDriver 承担 —— 与 WarCore 装配一致
    }
}

/// 可影响世界的主体(身份切面)。`id` 必须是**数字字符串** ——
/// `docs/engine/seams.md` §4.1 坑②:非数字 id → 动作标失败且不调
/// `apply_impact`,而世界史照样多一条事实。字符串在构造期定好,tick 内零格式化。
pub struct BenchUnit {
    number_id: i32,
    id: String,
    /// 被结算改写的状态。变化才写事实(before != after)。
    value: Cell<f32>,
}

impl BenchUnit {
    pub fn new(number_id: i32) -> Rc<Self> {
        Rc::new(BenchUnit {
            number_id,
            id: number_id.to_string(),
            value: Cell::new(0.0),
        })
    }

    #[must_use]
    pub fn value(&self) -> f32 {
        self.value.get()
    }
}

impl Target for BenchUnit {
    fn id(&self) -> &str {
        &self.id
    }
}

// ====================================================================
// 决策接缝:每主体每 tick 恰好 1 个 ResolvedAction
// ====================================================================

/// 战术驱动。**为什么走 `AiDriver` 而不是直接怼 ActionSubmitter**:
/// SimLoop 阶段③ 才是生产路径(阶段③ 产动作 → 阶段④ 统一结算),
/// 直接提交会把稳定序 / 批量提交 / 决策-影响分离全部绕过去,测到的就不是栈二。
pub struct BenchDriver {
    owning: i32,
    calls: Cell<u64>,
    action_seq: Cell<i32>,
}

impl BenchDriver {
    pub fn new(agent_id: i32) -> Rc<RefCell<Self>> {
        Rc::new(RefCell::new(BenchDriver {
            owning: agent_id,
            calls: Cell::new(0),
            action_seq: Cell::new(0),
        }))
    }

    /// 被调次数 —— 证明「每 tick 每主体恰好 1 个动作」不是空话。
    #[must_use]
    pub fn calls(&self) -> u64 {
        self.calls.get()
    }
}

impl AiDriver for BenchDriver {
    fn owning_agent_id(&self) -> i32 {
        self.owning
    }

    fn decide(&mut self, _view: &PerceptionView) -> Result<Vec<ResolvedAction>, SimError> {
        self.calls.set(self.calls.get() + 1);
        self.action_seq.set(self.action_seq.get() + 1);
        // C# 侧复用同一数组 + Task;Rust 契约返回 owned Vec —— 每次
        // 调用 1 个 Vec + 1 个 String 是 API 形状的最小分配,保留。
        Ok(vec![ResolvedAction {
            action_id: self.action_seq.get(),
            agent_id: self.owning,
            seq: 0, // submit_range 会按入队序覆写
            schema: SCHEMA_WORK.to_string(),
            payload: None, // C# string.Empty 对应:无载荷
        }])
    }
}

// ====================================================================
// 影响接缝
// ====================================================================

/// 动作 → 冲击事件。目标 = 动作主体自己(数字字符串)。
pub struct BenchTranslator {
    units: Vec<Rc<BenchUnit>>,
}

impl BenchTranslator {
    pub fn new(units: Vec<Rc<BenchUnit>>) -> Self {
        BenchTranslator { units }
    }
}

impl ActionTranslator for BenchTranslator {
    fn translate(&self, action: &ResolvedAction, view: &WorldView) -> Result<Option<ImpactEvent>, String> {
        let unit = &self.units[usize::try_from(action.agent_id).map_err(|e| e.to_string())?];
        Ok(Some(ImpactEvent {
            kind: 1,
            target_id: unit.id.clone(),
            intensity: 1.0,
            source: EventSource::SimEngineTrigger,
            tick_number: view.at,
            ..ImpactEvent::default()
        }))
    }
}

/// 数值裁决。改写 [`BenchUnit`] 的值并返回 1 条 `FieldChange`
/// → 每个动作在栈二里落 **2 条事实**(`ActionResolvedFact` + `StateChangedFact`)。
///
/// `calls` 是必读计数:seams.md §4.1 坑② 要求「必须同时暴露调用次数与
/// 事实条数两个计数」——只看事实条数会把静默失败误读成在工作。
pub struct BenchResolver {
    units: Vec<Rc<BenchUnit>>,
    /// 每主体一条分域流(装配期建好、长期持有)。
    streams: Vec<RefCell<SimRng>>,
    calls: Cell<u64>,
}

impl BenchResolver {
    pub fn new(units: &[Rc<BenchUnit>], world_seed: i32) -> Self {
        BenchResolver {
            units: units.to_vec(),
            streams: units
                .iter()
                .map(|u| {
                    RefCell::new(SimRng::new(
                        world_seed,
                        Some(&format!("agent.{}.impact", u.number_id)),
                    ))
                })
                .collect(),
            calls: Cell::new(0),
        }
    }

    /// `apply_impact` 实际被调次数(正确性对照计数)。
    #[must_use]
    pub fn calls(&self) -> u64 {
        self.calls.get()
    }
}

impl ImpactResolver for BenchResolver {
    fn apply_impact(&self, target: &shadow_empire_sim::core::target::TargetHandle, impact: &ImpactEvent) -> Result<ImpactResult, String> {
        self.calls.set(self.calls.get() + 1);
        // Target 契约只给 id;按数字 id 查自己的表(同一 Rc,见文件头注)。
        let idx = target.id().parse::<usize>().map_err(|e| format!("bad target id: {e}"))?;
        let unit = &self.units[idx];

        let before = unit.value.get();
        // 分域流抖动 —— 唯一随机源,且流长期持有
        let delta = impact.intensity + self.streams[idx].borrow_mut().next_float(-0.5, 0.5);
        let delta = if delta == 0.0 { 1.0 } else { delta }; // 保证必变 → 必写 StateChangedFact
        let mut after = before + delta;
        if after > 1000.0 || after < -1000.0 {
            after = 0.0; // 防止 f32 精度塌陷
        }
        unit.value.set(after);

        Ok(ImpactResult {
            target_id: Some(unit.id.clone()),
            kind: impact.kind,
            verdict: Some("bench".into()),
            changes: vec![shadow_empire_sim::core::impact_types::FieldChange::new(
                "value", before, after,
            )],
            ..ImpactResult::default()
        })
    }
}

/// `int agentId → TargetHandle`。越界返回 `None`(动作会标失败,不静默)。
pub struct BenchTargets {
    units: Vec<Rc<BenchUnit>>,
}

impl BenchTargets {
    pub fn new(units: Vec<Rc<BenchUnit>>) -> Self {
        BenchTargets { units }
    }
}

impl TargetLookup for BenchTargets {
    fn get(&self, agent_id: i32) -> Option<shadow_empire_sim::core::target::TargetHandle> {
        let i = usize::try_from(agent_id).ok()?;
        self.units.get(i).map(|u| Rc::clone(u) as _)
    }
}

// ====================================================================
// 路由 / 节奏
// ====================================================================

/// 消息延迟模式(任务 §四.B 的 5/6 两个场景)。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DelayMode {
    /// 每条 0~1 tick(与 C# BenchRouter 相同)—— 下个投递相位即达。
    Spread,
    /// 恒 0 —— 「大量已到期」:每条都在下一相位投递。
    Zero,
    /// 恒 `d`(远超运行窗口)——「大量尚未到期」:全程 0 投递,索引只增。
    Far(i32),
}

/// 收件人裁决。收件人 = `(from+1, from+2, …)` 的 `fanout` 个后继
/// (确定、无重复 —— `EventRouter::send` 对重复收件人直接报错)。
pub struct BenchRouter {
    agent_count: i32,
    fanout: i32,
    delay: DelayMode,
    rng: RefCell<SimRng>,
    /// 自己发出去的 (recipient, arrivesAt) 去重集合 —— 精确等于
    /// `InFlightQueue.by_recipient` 的**键**个数,用来验证
    /// 「键数与消息条数无关」这个结构性结论(C# 侧同款镜像)。
    index_keys: RefCell<std::collections::HashSet<u64>>,
    envelope_count: Cell<u64>,
}

impl BenchRouter {
    pub fn new(world_seed: i32, agent_count: i32, fanout: i32, delay: DelayMode) -> Rc<Self> {
        Rc::new(BenchRouter {
            agent_count,
            fanout,
            delay,
            rng: RefCell::new(SimRng::new(world_seed, Some("bench.route"))),
            index_keys: RefCell::new(std::collections::HashSet::new()),
            envelope_count: Cell::new(0),
        })
    }

    /// 索引键数(= 引擎红黑树节点数的镜像)。
    #[must_use]
    pub fn index_key_count(&self) -> u64 {
        self.index_keys.borrow().len() as u64
    }

    /// 发出的收件副本总数。
    #[must_use]
    pub fn envelope_count(&self) -> u64 {
        self.envelope_count.get()
    }

    // 复刻 InFlightQueue::make_key 的键布局:recipient(32) | arrivesAt(16) | idLow16(16)。
    // ⚠ MessageId::new_id 把 (u16)fnv1a16(worldSeed,"msg") 放在**低 16 位**,
    //   而那是**整个世界常量** → 每条消息的区分位相同,索引退化为
    //   (recipient, arrivesAt) 分桶,键数与消息条数无关。镜像只取前两段。
    fn index_key(recipient: i32, arrives_at: i32) -> u64 {
        ((u64::from(recipient as u32)) << 32) | (u64::from(arrives_at as u16) << 16)
    }
}

impl RoutePlanner for BenchRouter {
    fn decide(&self, envelope: &MessageEnvelope, _view: &WorldView) -> Vec<RoutedRecipient> {
        let mut buf = Vec::with_capacity(self.fanout.max(1) as usize);
        for k in 1..=self.fanout {
            let mut to = envelope.from + k;
            if to >= self.agent_count {
                to -= self.agent_count;
            }
            if to == envelope.from {
                continue; // 只有 1 个主体时避免自投重复
            }
            let delay = match self.delay {
                DelayMode::Spread => self.rng.borrow_mut().next_int(0, 2), // [0,2) → 0 或 1
                DelayMode::Zero => 0,
                DelayMode::Far(d) => d,
            };
            let arrives = envelope.issued_at + delay;
            self.index_keys.borrow_mut().insert(Self::index_key(to, arrives));
            self.envelope_count.set(self.envelope_count.get() + 1);
            buf.push(RoutedRecipient { to, arrives_at: arrives, trust: TrustLevel::Medium });
        }
        if buf.is_empty() {
            self.index_keys
                .borrow_mut()
                .insert(Self::index_key(envelope.from, envelope.issued_at));
            self.envelope_count.set(self.envelope_count.get() + 1);
            buf.push(RoutedRecipient {
                to: envelope.from,
                arrives_at: envelope.issued_at,
                trust: TrustLevel::Medium,
            });
        }
        buf
    }

    /// 栈二的投递路径是 `SimLoop::run_routing → EventRouter::deliver →
    /// InFlightQueue::pull`,路由接缝不参与投递(引擎里两者是独立的接缝)。
    /// 本基准不覆写投递 —— 有调用方在循环外走本接缝时响亮失败,不静默。
    ///
    /// # Panics
    /// 一律:基准路由器不承载投递。
    fn pull_for(&self, _recipient: i32, _at: i32, _view: &WorldView) -> Vec<Rc<shadow_empire_sim::events::envelope::MessageEnvelope>> {
        panic!(
            "BenchRouter does not override delivery. Stack-2 delivers via \
             EventRouter::deliver -> InFlightQueue::pull (see ADR-0009 D4)."
        );
    }
}

/// 永不挂起朝会、永不跑战略层(无 LLM)。
pub struct BenchCadence;

impl StrategicCadence for BenchCadence {
    fn strategic_interval_ticks(&self) -> i32 {
        7
    }
    fn is_player_suspended(&self, _tick: i32) -> bool {
        false
    }
    fn should_run_strategic(&self, _agent_id: i32, _view: &WorldView) -> bool {
        false
    }
}

/// `PayloadRef` 构造集中此处。
#[must_use]
pub fn bench_payload() -> PayloadRef {
    PayloadRef {
        schema: "bench.v1".to_string(),
        content_id: 0,
        size_bytes: 4,
    }
}

/// 装配好的消息负载参数。
#[derive(Debug, Clone, Copy)]
pub struct MessageLoad {
    /// 每主体每 tick 发送条数。
    pub per_agent_per_tick: i32,
    /// 每条消息的收件人数。
    pub fanout: i32,
    pub delay: DelayMode,
}

impl MessageLoad {
    #[must_use]
    pub fn none() -> Self {
        MessageLoad { per_agent_per_tick: 0, fanout: 0, delay: DelayMode::Zero }
    }
}

/// 注册表构造委托(便于 harness 单点装配)。
pub fn build_registry(
    agents: Vec<Rc<RefCell<BenchAgent>>>,
) -> Result<AgentRegistry, SimError> {
    let handles: Vec<shadow_empire_sim::decision::agent::AgentHandle> = agents
        .into_iter()
        .map(|a| Rc::clone(&a) as shadow_empire_sim::decision::agent::AgentHandle)
        .collect();
    AgentRegistry::new(handles, &shadow_empire_sim::decision::agent::DefaultSimLoopConfig::default())
}

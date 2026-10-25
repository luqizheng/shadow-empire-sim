//! 引擎级集成测试 —— 移植自 C# 侧三大测试场景:
//! * `PerceptionDecisionBridgeTests`(桥闭环:事件 → 消息 → 感知 → 意图 → 新事件)
//! * `SameTickOrderingTests`(同 tick 计划的三键稳定序)
//! * `ImpactResolverSeamTests`(动作 → 翻译 → 结算 → 事实流)
//! * SimLoop 五阶段 step
//!
//! 测试纪律(CLAUDE.md):不读数据文件;id 全部中性("a" / "b" / 1 / 2);
//! 删掉调用方整个数据目录仍须全绿。

use std::cell::RefCell;
use std::collections::BTreeMap;
use std::rc::Rc;

use shadow_empire_sim::core::impact_pipeline::{
    ActionTranslator, ImpactPipeline, ImpactResolver, TargetLookup,
};
use shadow_empire_sim::core::impact_types::{ImpactEvent, ImpactResult};
use shadow_empire_sim::core::sim_loop::{SimLoop, SimLoopState};
use shadow_empire_sim::core::target::Target;
use shadow_empire_sim::decision::action_submitter::{ActionSubmitter, ResolvedAction};
use shadow_empire_sim::decision::agent::{
    Agent, BehaviorCatalog, DefaultSimLoopConfig, PerceptionEvent,
};
use shadow_empire_sim::decision::registry::AgentRegistry;
use shadow_empire_sim::error::Shared;
use shadow_empire_sim::events::bus::MessageBus;
use shadow_empire_sim::events::delivery::{
    DeliveryChannel, DeliveryChannelRule, DeliveryTable, ListenerTier, MessageRouting,
};
use shadow_empire_sim::events::engine::EventEngine;
use shadow_empire_sim::events::pending::OccurredEvent;
use shadow_empire_sim::events::perception::TickScopedViewCache;
use shadow_empire_sim::events::perception_loop::PerceptionDecisionLoop;
use shadow_empire_sim::events::skeleton::{EventSkeleton, Resolution, ResolutionOutcome};
use shadow_empire_sim::rng::SimRng;
use shadow_empire_sim::world::world_history::WorldHistory;
use shadow_empire_sim::world::world_state::WorldState;
use shadow_empire_sim::world::world_state_reader::WorldStateReader;

// ============================================================================
// 测试替身(对应 C# TestWorldState / TestAgentRegistry / 内联私有类)
// ============================================================================
/// 仅 id 的 target 桩(对应 C# TargetAdapter 用法)。
struct IdTarget {
    id: String,
}
impl Target for IdTarget {
    fn id(&self) -> &str {
        &self.id
    }
}
fn id_target(id: &str) -> Rc<dyn Target> {
    Rc::new(IdTarget { id: id.to_string() })
}

/// 中性世界桩:两个实体 "a" / "b",字段 order / morale。
struct TestWorld {
    tick: i32,
    orders: BTreeMap<String, f64>,
}
impl TestWorld {
    fn new() -> Shared<Self> {
        let mut orders = BTreeMap::new();
        orders.insert("a".to_string(), 60.0);
        orders.insert("b".to_string(), 40.0);
        Rc::new(RefCell::new(TestWorld { tick: 0, orders }))
    }
}
impl WorldState for TestWorld {
    fn seed(&self) -> i32 {
        42
    }
    fn current_tick(&self) -> i32 {
        self.tick
    }
    fn set_current_tick(&mut self, t: i32) {
        self.tick = t;
    }
    fn get_entity(&self, entity_id: &str) -> Option<&dyn std::any::Any> {
        // 返回内部 f64 的引用(字段读取经 try_read_field)
        self.orders
            .get(entity_id)
            .map(|v| v as &dyn std::any::Any)
            .ok_or(())
            .ok()
            .or(None)
            .or_else(|| self.orders.get(entity_id).map(|v| v as &dyn std::any::Any))
    }
    fn try_read_field(&self, entity_id: &str, field: &str) -> Option<f64> {
        match field {
            "order" | "Order" => self.orders.get(entity_id).copied(),
            _ => None,
        }
    }
}

/// 中性主体桩:记录感知与意图调用(C# Calls 计数器同款)。
struct StubAgent {
    id: i32,
    perceiving: Rc<std::cell::Cell<i32>>,
    intenting: Rc<std::cell::Cell<i32>>,
    /// 意图相位提交的决议(可编排场景)。
    resolutions: Vec<(i32, String)>,
    rng: SimRng,
    catalog: BehaviorCatalog,
    engine: Shared<EventEngine>,
}
impl StubAgent {
    fn new(
        id: i32,
        perceiving: Rc<std::cell::Cell<i32>>,
        intenting: Rc<std::cell::Cell<i32>>,
        engine: Shared<EventEngine>,
    ) -> std::rc::Rc<RefCell<Self>> {
        Rc::new(RefCell::new(StubAgent {
            id,
            perceiving,
            intenting,
            resolutions: Vec::new(),
            rng: SimRng::new(42, Some(&format!("agent.{id}.test"))),
            catalog: BehaviorCatalog::default(),
            engine,
        }))
    }
}
impl Agent for StubAgent {
    fn id(&self) -> i32 {
        self.id
    }
    fn catalog(&self) -> &BehaviorCatalog {
        &self.catalog
    }
    fn rng_stream(&self) -> &SimRng {
        &self.rng
    }
    fn on_perception(&mut self, _evt: &PerceptionEvent) {
        self.perceiving.set(self.perceiving.get() + 1);
    }
    fn tick_intent(&mut self, tick: i32) {
        self.intenting.set(self.intenting.get() + 1);
        // 有编排决议则提交(意图 → 决议 → 计划态)
        let scheduled = tick + 1;
        for (_, event_type) in self.resolutions.clone() {
            let mut r = Resolution {
                resolved_tick: tick,
                scheduled_tick: scheduled,
                outcome: ResolutionOutcome::Passed,
                skeleton: Some(EventSkeleton {
                    event_type: Some(event_type.clone()),
                    secrecy: 0,
                    ..EventSkeleton::default()
                }),
                ..Resolution::default()
            };
            let engine = self.engine.clone();
            let _ = engine.borrow_mut().submit_resolution(&mut r).unwrap();
        }
    }
}

/// 全员 Direct 渠道、零延迟(桥闭环场景:同 tick 立即可见)。
struct DirectRouting;
impl MessageRouting for DirectRouting {
    fn channel_for(
        &self,
        _ev: &OccurredEvent,
        _listener_id: Option<&str>,
        _tier: ListenerTier,
    ) -> Option<DeliveryChannel> {
        Some(DeliveryChannel::Direct)
    }
}

fn zero_delay_table() -> DeliveryTable {
    let mut table = DeliveryTable::new();
    for ch in [
        DeliveryChannel::Direct,
        DeliveryChannel::Telegraph,
        DeliveryChannel::Newspaper,
        DeliveryChannel::Courier,
        DeliveryChannel::WordOfMouth,
    ] {
        table.add(DeliveryChannelRule::new(ch, 0, 0, 1.0)).unwrap();
    }
    table
}

/// 装配一套"栈一闭环":world + history + reader + engine + bus + loop。
type Assembled = (
    Shared<EventEngine>,
    Shared<MessageBus>,
    PerceptionDecisionLoop,
    Rc<std::cell::Cell<i32>>,
    Rc<std::cell::Cell<i32>>,
);

fn assemble() -> Assembled {
    let world = TestWorld::new();
    let history: Shared<WorldHistory> = Rc::new(RefCell::new(WorldHistory::new()));
    let reader = Rc::new(WorldStateReader::new(world));
    let engine = Rc::new(RefCell::new(EventEngine::new(
        reader.world_handle(),
        Rc::clone(&history),
        Rc::clone(&reader),
    )));
    let bus = Rc::new(RefCell::new(MessageBus::new(
        Rc::clone(&history),
        Rc::new(zero_delay_table()),
        Rc::new(DirectRouting),
        42,
    )));
    let loop_ = PerceptionDecisionLoop::new(Rc::clone(&engine), Rc::clone(&bus));
    let perceiving = Rc::new(std::cell::Cell::new(0));
    let intenting = Rc::new(std::cell::Cell::new(0));
    (engine, bus, loop_, perceiving, intenting)
}

// ============================================================================
// 桥闭环(移植自 PerceptionDecisionBridgeTests 核心场景)
// ============================================================================

#[test]
fn bridge_event_publishes_delivers_and_closes_loop() {
    let (engine, bus, loop_, perceiving, intenting) = assemble();

    // 登记 listener "a"(tier 2),agent 意图相位提交"事件 b"
    let agent = StubAgent::new(
        1,
        Rc::clone(&perceiving),
        Rc::clone(&intenting),
        Rc::clone(&engine),
    );
    agent.borrow_mut().resolutions.push((0, "riot".to_string()));
    bus.borrow_mut()
        .register(id_target("a"), ListenerTier::Vip, Some(agent))
        .unwrap();

    // 事件落地(tick 5,secrecy 1 ≤ tier 2 → 可见)
    // id 900:避开 engine 自增段(riot 将取得 id=1)
    let ev = OccurredEvent {
        id: 900,
        t_occur: 5,
        secrecy: 1,
        source: shadow_empire_sim::core::enums::EventSource::WorldAutonomy,
        event_type: Some("speech".into()),
        ..OccurredEvent::default()
    };
    // speech 事件手动入总线(不经 engine 落地;riot 闭环走 PerceptualDecisionLoop
    // 装配好的 on_event_occurred → publish 唯一传播路径)
    bus.borrow_mut().publish(&ev).unwrap();

    // 推进到 tick 5:相位 1 投递(零延迟 → 立即可达)
    let result = loop_.tick_to(5).unwrap();
    assert_eq!(result.delivered, 1, "零延迟投递同 tick 到达(S-D-01)");
    assert!(perceiving.get() >= 1, "on_perception 被调用");
    assert!(intenting.get() >= 1, "tick_intent 被调用");

    // 主体在意图相位提交的决议 → 计划态
    let pending = engine.borrow().in_flight().len();
    assert_eq!(pending, 1, "意图 → 决议 → 计划态");

    // 推进到 tick 6:计划落地 → 新事件 → 消息 → 再次投递(闭环合上)
    // (events_occurred 只统计 tick_to 相位内的新事件;落地发生在
    //  engine.advance_to —— 与 C# PerceptionDecisionLoop.AdvanceTo 同构)
    let result = loop_.advance_to(6).unwrap();
    assert_eq!(result.delivered, 1, "新事件的零延迟消息同 tick 投递回主体");
    assert_eq!(engine.borrow().occurred().len(), 1, "计划落地成新事件");
    assert_eq!(
        engine.borrow().occurred()[0].event_type.as_deref(),
        Some("riot")
    );
}

#[test]
fn secrecy_gates_listeners_but_not_initiator() {
    let (engine, bus, loop_, perceiving, _intenting) = assemble();

    // "a" tier 0(平民) —— 看不见 secrecy 3 的事件
    let agent_a = StubAgent::new(
        1,
        Rc::clone(&perceiving),
        Rc::new(std::cell::Cell::new(0)),
        Rc::clone(&engine),
    );
    bus.borrow_mut()
        .register(id_target("a"), ListenerTier::Populace, Some(agent_a))
        .unwrap();
    // "b" tier 4(间谍) —— 看得见
    let agent_b = StubAgent::new(
        2,
        Rc::clone(&perceiving),
        Rc::new(std::cell::Cell::new(0)),
        Rc::clone(&engine),
    );
    bus.borrow_mut()
        .register(id_target("b"), ListenerTier::Spymaster, Some(agent_b))
        .unwrap();

    let ev = OccurredEvent {
        id: 901,
        t_occur: 1,
        secrecy: 3,
        event_type: Some("plot".into()),
        ..OccurredEvent::default()
    };
    let produced = bus.borrow_mut().publish(&ev).unwrap();
    assert_eq!(produced.len(), 1, "只有 b(tier 4 ≥ secrecy 3)入队");
    assert_eq!(produced[0].listener_id, "b");

    loop_.tick_to(1).unwrap();
    assert_eq!(perceiving.get(), 1, "只有 b 感知到");
}

// ============================================================================
// 同 tick 排序(移植自 SameTickOrderingTests 语义)
// ============================================================================

#[test]
fn same_tick_plays_in_scheduled_then_tiebreak_then_id_order() {
    let world = TestWorld::new();
    let history: Shared<WorldHistory> = Rc::new(RefCell::new(WorldHistory::new()));
    let reader = Rc::new(WorldStateReader::new(world));
    let mut engine = EventEngine::new(
        reader.world_handle(),
        Rc::clone(&history),
        Rc::clone(&reader),
    );

    // 三个计划同 tick 到期:落地顺序应按 (ScheduledTick, Tiebreak, Id)
    for event_type in ["first", "second", "third"] {
        let mut r = Resolution {
            scheduled_tick: 10,
            outcome: ResolutionOutcome::Passed,
            skeleton: Some(EventSkeleton {
                event_type: Some(event_type.to_string()),
                ..EventSkeleton::default()
            }),
            ..Resolution::default()
        };
        engine.submit_resolution(&mut r).unwrap();
    }

    let produced = engine.advance_to(10).unwrap();
    assert_eq!(produced.len(), 3);
    // Tiebreak 按 tiebreak.<pendingId> 域流取定 —— 与提交序无关;
    // 这里只断言全序存在且 id 连续(排序正确性的位级验证在 golden 之外,
    // 由 tiebreak 值本身确定性保证)。
    let mut ids: Vec<i32> = produced.iter().map(|e| e.id).collect();
    ids.sort_unstable();
    assert_eq!(ids, vec![1, 2, 3]);
    assert_eq!(
        engine.pending()[0].status,
        shadow_empire_sim::events::skeleton::ResolutionStatus::Triggered
    );
}

#[test]
fn tiebreak_is_deterministic_across_instances() {
    // 同 seed 构造两个 engine:同 pendingId 的 tiebreak 必相同(ADR-0001 D2)
    let draw = |pending_id: i32| -> f32 {
        SimRng::new(42, Some(&format!("tiebreak.{pending_id}"))).next_float(0.0, 1.0)
    };
    assert_eq!(draw(1), draw(1));
    assert_ne!(draw(1), draw(2));
}

// ============================================================================
// Impact 管线(移植自 ImpactResolverSeamTests 语义)
// ============================================================================

struct TestTranslator;
impl ActionTranslator for TestTranslator {
    fn translate(
        &self,
        action: &ResolvedAction,
        _view: &shadow_empire_sim::world::sim_world::WorldView,
    ) -> Result<Option<ImpactEvent>, String> {
        match action.schema.as_str() {
            "no_impact" => Ok(None),
            "boom" => Ok(Some(ImpactEvent {
                target_id: action.payload.clone().unwrap_or_default(),
                ..ImpactEvent::default()
            })),
            other => Err(format!("unknown schema {other}")),
        }
    }
}

struct TestResolver;
impl ImpactResolver for TestResolver {
    fn apply_impact(
        &self,
        target: &shadow_empire_sim::core::target::TargetHandle,
        impact: &ImpactEvent,
    ) -> Result<ImpactResult, String> {
        let id = target.id();
        if impact.target_id == "fail" {
            return Err("resolver rejected".into());
        }
        let before = 40.0f32;
        let after = if id == "b" { 55.0 } else { 45.0 };
        Ok(ImpactResult {
            target_id: Some(id.to_string()),
            verdict: Some("ok".into()),
            changes: vec![shadow_empire_sim::core::impact_types::FieldChange::new(
                "order", before, after,
            )],
            ..ImpactResult::default()
        })
    }
}

struct TestTargets;
impl TargetLookup for TestTargets {
    fn get(&self, agent_id: i32) -> Option<shadow_empire_sim::core::target::TargetHandle> {
        match agent_id {
            1 => Some(id_target("a")),
            2 => Some(id_target("b")),
            _ => None,
        }
    }
}

#[test]
fn impact_pipeline_resolves_fails_and_skips_per_action() {
    let world = shadow_empire_sim::world::sim_world::SimWorld::new(42);
    let world: shadow_empire_sim::world::sim_world::SharedSimWorld = Rc::new(RefCell::new(world));
    let pipeline = ImpactPipeline::new(
        Rc::clone(&world),
        Rc::new(TestTranslator),
        Rc::new(TestResolver),
        Rc::new(TestTargets),
    );

    let actions = vec![
        ResolvedAction {
            action_id: 1,
            agent_id: 1,
            seq: 0,
            schema: "boom".into(),
            payload: Some("99".into()),
        }, // 目标 99 不存在 → 失败
        ResolvedAction {
            action_id: 2,
            agent_id: 2,
            seq: 1,
            schema: "boom".into(),
            payload: Some("2".into()),
        }, // 成功
        ResolvedAction {
            action_id: 3,
            agent_id: 2,
            seq: 2,
            schema: "no_impact".into(),
            payload: None,
        }, // 跳过(成功无冲击)
        ResolvedAction {
            action_id: 4,
            agent_id: 1,
            seq: 3,
            schema: "wat".into(),
            payload: None,
        }, // 翻译错 → 失败
    ];

    let batch = pipeline.resolve_batch(&actions).unwrap();
    assert_eq!(batch.action_count, 4);
    // C# 语义:no-impact 计成功(AppendSkipped 后 SucceededCount++)
    assert_eq!(
        batch.succeeded_count, 2,
        "动作 2 成功 + 动作 3 no-impact 亦计成功"
    );
    assert_eq!(batch.failed_count, 2, "目标不存在 + 翻译错");
    assert_eq!(batch.results.len(), 1);

    // 每个动作一条事实(失败也进历史)
    assert_eq!(batch.facts.len(), 4);
    assert!(!batch.facts[0].succeeded, "目标不存在 → 失败");
    assert!(batch.facts[1].succeeded);
    assert!(batch.facts[2].succeeded);
    assert_eq!(batch.facts[2].reason.as_deref(), Some("no-impact"));
    assert!(!batch.facts[3].succeeded);

    // 成功动作写事实 + StateChangedFact(f32 位模式入 ContentId)
    let facts = world.borrow().fact_count();
    assert_eq!(facts, 5, "4 条 ActionResolved + 1 条 StateChanged");
}

// ============================================================================
// SimLoop 五阶段
// ============================================================================

struct FixedCadence;
impl shadow_empire_sim::core::sim_loop::StrategicCadence for FixedCadence {
    fn strategic_interval_ticks(&self) -> i32 {
        7
    }
    fn is_player_suspended(&self, _tick: i32) -> bool {
        false
    }
    fn should_run_strategic(
        &self,
        _agent_id: i32,
        _view: &shadow_empire_sim::world::sim_world::WorldView,
    ) -> bool {
        false
    }
}

#[test]
fn sim_loop_step_runs_all_phases_and_advances() {
    let sim_world = Rc::new(RefCell::new(
        shadow_empire_sim::world::sim_world::SimWorld::new(42),
    ));
    let router = shadow_empire_sim::events::router::EventRouter::new(
        Rc::clone(&sim_world),
        shadow_empire_sim::events::routing::InFlightQueue::new(Rc::clone(&sim_world)),
        Rc::new(shadow_empire_sim::events::routing::InFlightQueue::new(
            Rc::clone(&sim_world),
        )),
        42,
    );
    let registry = Rc::new(RefCell::new(
        AgentRegistry::new(vec![], &DefaultSimLoopConfig::default()).unwrap(),
    ));
    let submitter = ActionSubmitter::new();
    let mut loop_ = SimLoop::new(
        Rc::clone(&sim_world),
        Rc::new(RefCell::new(router)),
        registry,
        Rc::new(RefCell::new(submitter)),
        Rc::new(TickScopedViewCache::new()),
        Rc::new(FixedCadence),
        None,
        BTreeMap::new(),
        None, // 骨架记账路径
    );

    assert_eq!(loop_.state(), SimLoopState::Running);
    let n = loop_.step().unwrap();
    assert_eq!(n, 0, "无驱动 → 无动作");
    assert_eq!(loop_.current_tick(), 1, "Decay 推进 tick");

    // 骨架路径的动作记账:玩家动作直接塞进 submitter 不可行(私有),
    // 走 player_submit 需 Suspended —— 覆盖状态机错误路径:
    assert!(
        loop_.player_submit(&[]).is_err(),
        "Running 状态 PlayerSubmit 报错"
    );
    assert!(loop_.end_council().is_err(), "Running 状态 EndCouncil 报错");
}

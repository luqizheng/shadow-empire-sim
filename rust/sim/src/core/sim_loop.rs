//! `SimLoop.cs` 移植 —— 编排循环与朝会状态机。
//!
//! 阶段顺序不可合并:Routing → Perception → TacticalDecision → Impact
//!                                → [StrategicDecision] → Decay
//!
//! 关键不变量:
//!   1. 五阶段不可合并(各阶段的理由见 05 §2.1)。
//!   2. 每阶段独立稳定排序(agentId asc / (action.seq, action.id) asc)。
//!   3. 决定 → 影响必须可分离:决策只收集动作,Impact 统一落地。
//!   4. 朝会期间 tick **不增加**,view **冻结**(SimWorld::snapshot_for_council)。
//!   5. 朝会启动瞬间同步发起 AI 战略调度,不等玩家决策。
//!   6. PRNG 域按用途分离:routing / perception / decision-tactical
//!      / decision-strategic / impact / world。

use std::collections::BTreeMap;
use std::rc::Rc;

use crate::core::impact_pipeline::{compare_actions, ImpactPipeline};
use crate::decision::action_submitter::{ActionSubmitter, ActionSubmitterFace, ResolvedAction};
use crate::decision::registry::SharedAgentRegistry;
use crate::error::SimError;
use crate::events::envelope::MessageEnvelope;
use crate::events::perception::{PerceptionView, PerceptionViewCache};
use crate::events::router::EventRouter;
use crate::world::fact::ActionResolvedFact;
use crate::world::sim_world::SharedSimWorld;

/// 共享的事件路由器句柄(C# 里 `Battle` 与 `SimLoop` 持有**同一个**
/// `EventRouter` 对象 —— Rust 所有权模型下用共享句柄复刻该语义)。
pub type SharedEventRouter = std::rc::Rc<std::cell::RefCell<EventRouter>>;

/// 共享的动作提交器句柄(同 [`SharedEventRouter`]:C# 里 `Battle` 与
/// `SimLoop` 持有同一个 `ActionSubmitter` —— 意图阶段提交、Impact 阶段取走)。
pub type SharedActionSubmitter = std::rc::Rc<std::cell::RefCell<ActionSubmitter>>;

/// Sim Loop 状态。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum SimLoopState {
    /// 正常推进。
    #[default]
    Running = 0,
    /// 玩家朝会中 —— tick 不增加,view 冻结,AI 战略已在跑。
    Suspended = 1,
    /// 玩家已提交,等 AI 战略完成。
    AwaitingAi = 2,
}

/// 阶段枚举。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum SimPhase {
    Routing = 0,
    Perception = 1,
    TacticalDecision = 2,
    Impact = 3,
    StrategicDecision = 4,
    Decay = 5,
}

/// 战略层节奏接缝(ADR-0012 D5)—— **由游戏制作者注入,引擎不写死**。
///
/// 例:回合制 `strategic_interval_ticks() = ticksPerDay * 7`,战略 tick 必挂起
/// 开朝会;实时策略 = 30;纯回合 = 1。
pub trait StrategicCadence {
    /// 战略层触发的 tick 间隔。
    fn strategic_interval_ticks(&self) -> i32;

    /// 该 tick 是否挂起等玩家开朝会。
    fn is_player_suspended(&self, tick: i32) -> bool;

    /// 该主体本 tick 是否值得跑 LLM(触发条件由游戏制作者决定)。
    fn should_run_strategic(
        &self,
        agent_id: i32,
        view: &crate::world::sim_world::WorldView,
    ) -> bool;

    /// 战略 tick 是否到期。默认实现:tick % interval == 0。
    fn is_strategic_tick(&self, tick: i32) -> Result<bool, SimError> {
        if self.strategic_interval_ticks() <= 0 {
            return Err(SimError::Configuration(format!(
                "StrategicIntervalTicks must be positive, got {}",
                self.strategic_interval_ticks()
            )));
        }
        Ok(tick % self.strategic_interval_ticks() == 0)
    }
}

/// 战略调度接缝(ADR-0010 D7)—— LLM 调用的执行器。
///
/// 引擎不绑任何 vendor SDK。调用方实现本 trait(内部用 LLamaSharp /
/// OpenAI / llama-cpp-2 / ...),返回该主体产出的动作。战术层**不经过**本接口。
///
/// **async 的处置(差异表 #10)**:C# `RunAsync` 立即返回 Task,与玩家决策
/// 并行;Rust 零依赖约束下本接缝为**同步** —— 调用方需要真并行时在自己
/// 的线程里跑调度器,再把结果交给 `SimLoop::submit_strategic_result`。
/// 可复现语义不受影响(动作提交仍按 agentId 稳定排序)。
pub trait StrategicScheduler {
    /// 为一批主体跑战略决策,返回 agentId → 动作列表。
    fn run(
        &mut self,
        candidates: &[crate::decision::agent::AgentHandle],
    ) -> BTreeMap<i32, Vec<ResolvedAction>>;
}

/// 编排循环(ADR-0012 D2)。
pub struct SimLoop {
    world: SharedSimWorld,
    router: SharedEventRouter,
    registry: SharedAgentRegistry,
    submitter: SharedActionSubmitter,
    perception_cache: Rc<dyn PerceptionViewCache>,
    cadence: Rc<dyn StrategicCadence>,
    /// 可为 None(无战略层游戏)。
    strategic: Option<Rc<std::cell::RefCell<dyn StrategicScheduler>>>,
    drivers: BTreeMap<i32, Rc<std::cell::RefCell<dyn crate::decision::ai_driver::AiDriver>>>,
    /// 可为 None(骨架记账路径)。
    impact: Option<ImpactPipeline>,

    strategic_result: Option<BTreeMap<i32, Vec<ResolvedAction>>>,
    state: SimLoopState,
}

impl SimLoop {
    /// 装配。`strategic` / `impact` 可为 `None`(分别对应无战略层游戏 / 骨架记账)。
    #[allow(clippy::too_many_arguments)]
    pub fn new(
        world: SharedSimWorld,
        router: SharedEventRouter,
        registry: SharedAgentRegistry,
        submitter: SharedActionSubmitter,
        perception_cache: Rc<dyn PerceptionViewCache>,
        cadence: Rc<dyn StrategicCadence>,
        strategic: Option<Rc<std::cell::RefCell<dyn StrategicScheduler>>>,
        drivers: BTreeMap<i32, Rc<std::cell::RefCell<dyn crate::decision::ai_driver::AiDriver>>>,
        impact: Option<ImpactPipeline>,
    ) -> Self {
        SimLoop {
            world,
            router,
            registry,
            submitter,
            perception_cache,
            cadence,
            strategic,
            drivers,
            impact,
            strategic_result: None,
            state: SimLoopState::Running,
        }
    }

    #[must_use]
    pub fn state(&self) -> SimLoopState {
        self.state
    }

    #[must_use]
    pub fn current_tick(&self) -> i32 {
        self.world.borrow().current_tick()
    }

    // ------------------------------------------------------------------
    // 阶段
    // ------------------------------------------------------------------

    /// 阶段 ① Routing —— 消息送达。返回 id 升序的 (agentId → 信封列表)。
    pub fn run_routing(&mut self, at: i32) -> BTreeMap<i32, Vec<Rc<MessageEnvelope>>> {
        let mut delivered = BTreeMap::new();
        for agent in self.registry.borrow().all() {
            let id = agent.borrow().id();
            let msgs = self.router.borrow_mut().deliver(id, at);
            if !msgs.is_empty() {
                delivered.insert(id, msgs);
            }
        }
        delivered
    }

    /// 阶段 ② Perception —— 为每个主体构造 view(走缓存)。id 升序返回。
    pub fn run_perception(
        &self,
        at: i32,
        delivered: &BTreeMap<i32, Vec<Rc<MessageEnvelope>>>,
    ) -> BTreeMap<i32, PerceptionView> {
        let world = self.world.borrow_mut().view(); // 朝会期间返回冻结快照
        let hash = world.compute_hash();
        let mut views = BTreeMap::new();

        for agent in self.registry.borrow().all() {
            let owner_id = agent.borrow().id();
            let msgs = delivered.get(&owner_id);

            let observed = extract_senders(msgs);
            let event_count = observed.len() as i32;

            let view = self
                .perception_cache
                .get_or_build(owner_id, at, hash, &mut || {
                    PerceptionView::new(owner_id, at, hash, event_count)
                        .with_world(Rc::clone(&world))
                        .with_observed_from(observed.clone())
                });
            views.insert(owner_id, view);
        }

        views
    }

    /// 阶段 ③ TacticalDecision —— 战术层(零 LLM)。返回提交的动作数。
    ///
    /// # Errors
    /// 驱动决策失败(如无节点命中)→ 传播 `SimError`(不静默跳过)。
    pub fn run_tactical_decision(
        &self,
        views: &BTreeMap<i32, PerceptionView>,
    ) -> Result<i32, SimError> {
        let mut submitted = 0;
        for (agent_id, view) in views {
            // SortedDictionary → id 升序
            let Some(driver) = self.drivers.get(agent_id) else {
                continue;
            };

            let actions = driver.borrow_mut().decide(view)?;
            if actions.is_empty() {
                continue;
            }
            let n = actions.len() as i32;
            self.submitter.borrow_mut().submit_range(actions);
            submitted += n;
        }
        Ok(submitted)
    }

    /// 阶段 ④ Impact —— 统一落地(战术 + 战略 + 玩家动作一视同仁)。
    ///
    /// 两条路径:
    ///   1. 注入了 `ImpactPipeline` → 走调用方接缝(ActionTranslator →
    ///      ImpactResolver → 事实流)。这是生产路径。
    ///   2. 未注入 → 每个动作标 `succeeded=true / reason=None` 直接记账。
    ///      这是**骨架路径**,仅用于无结算需求的游戏或单元测试。
    pub fn run_impact(&mut self) -> Result<Vec<Rc<ActionResolvedFact>>, SimError> {
        let actions = self.submitter.borrow_mut().drain_for_impact();
        if actions.is_empty() {
            return Ok(Vec::new());
        }

        // 路径①:走调用方接缝
        if let Some(impact) = &self.impact {
            return Ok(impact.resolve_batch(&actions)?.facts);
        }

        // 路径②:骨架记账。稳定排序:(seq asc, agentId asc, schema ordinal)
        let mut sorted = actions;
        sorted.sort_by(compare_actions);

        let mut facts = Vec::with_capacity(sorted.len());
        for a in &sorted {
            let fact_id = self.world.borrow_mut().next_fact_id();
            let at = self.world.borrow().current_tick();
            let fact = Rc::new(ActionResolvedFact::new(
                fact_id,
                at,
                crate::world::fact::CauseRef::from_action(a.action_id),
                a.action_id,
                a.agent_id,
                a.schema.clone(),
                true,
                None,
            ));
            self.world.borrow_mut().append(fact.clone())?;
            facts.push(fact);
        }
        Ok(facts)
    }

    /// 朝会结束 —— 解冻世界 + 复位状态机到 Running(ADR-0012 D4)。
    ///
    /// **本方法不推进 tick** —— 推进是 `run_decay` 的职责。
    ///
    /// 调用顺序(由调用方掌控):`player_submit → wait_for_strategic_completion
    /// → run_impact → end_council → run_decay`。把 `run_impact()` 放在
    /// `end_council()` **之前**是必须的 —— 解冻后 `world.view()` 即为非冻结
    /// 快照,影响结算会读到玩家本不该看到的状态。
    ///
    /// # Errors
    /// Running 状态下调用(C# 同:状态机必须有写回 Running 的边,
    /// 否则一个 SimLoop 实例只开得成一次朝会)。
    pub fn end_council(&mut self) -> Result<(), SimError> {
        if self.state == SimLoopState::Running {
            return Err(SimError::Configuration(format!(
                "EndCouncil called in state {:?}, expected Suspended or AwaitingAi",
                self.state
            )));
        }

        self.world.borrow_mut().end_council();
        self.strategic_result = None;
        self.state = SimLoopState::Running;
        Ok(())
    }

    /// 阶段 ⑥ Decay —— 推进 tick(唯一失效 view 的地方)。
    pub fn run_decay(&mut self) -> Result<(), SimError> {
        self.world.borrow_mut().advance();
        let tick = self.world.borrow().current_tick();
        self.perception_cache.invalidate_tick(tick);
        self.router.borrow_mut().begin_tick(tick)?;
        self.submitter.borrow_mut().begin_tick(tick)?;
        Ok(())
    }

    // ------------------------------------------------------------------
    // 朝会状态机
    // ------------------------------------------------------------------

    /// 进入朝会 —— **同步启动 AI 战略调度,不等玩家决策**(ADR-0012 D6)。
    ///
    /// 副作用:① 冻结 view ② 跑 AI 战略调度 ③ 状态置 Suspended。
    /// (差异表 #10:Rust 侧调度同步完成;真并行由调用方在自己线程跑后
    /// `submit_strategic_result` 交回。)
    ///
    /// # Errors
    /// 非 Running 状态调用。
    pub fn suspend_for_council(&mut self) -> Result<(), SimError> {
        if self.state != SimLoopState::Running {
            return Err(SimError::Configuration(format!(
                "SuspendForCouncil called in state {:?}, expected Running",
                self.state
            )));
        }

        self.world.borrow_mut().snapshot_for_council(); // 冻结 view
        self.state = SimLoopState::Suspended;

        let Some(scheduler) = &self.strategic else {
            return Ok(());
        }; // 无战略层的游戏

        // 收集候选:LlmCapable(引擎硬过滤) + 触发条件(游戏制作者决定)
        let view = self.world.borrow_mut().view();
        let candidates: Vec<_> = self
            .registry
            .borrow()
            .llm_candidates()
            .iter() // 已按 id 升序
            .filter(|a| {
                let id = a.borrow().id();
                self.cadence.should_run_strategic(id, &view)
            })
            .cloned()
            .collect();

        if candidates.is_empty() {
            return Ok(());
        }

        // 同步跑完并缓存结果(wait_for_strategic_completion 消费)。
        let result = scheduler.borrow_mut().run(&candidates);
        if !result.is_empty() {
            self.strategic_result = Some(result);
        }
        Ok(())
    }

    /// (真并行装配路径)调用方把自己线程里跑完的战略结果交回 loop。
    pub fn submit_strategic_result(&mut self, result: BTreeMap<i32, Vec<ResolvedAction>>) {
        if !result.is_empty() {
            self.strategic_result = Some(result);
        }
    }

    /// 玩家提交决策 —— 与 AI 决策同等地位,进同一队列。
    ///
    /// # Errors
    /// 非 Suspended 状态调用。
    pub fn player_submit(&mut self, actions: &[ResolvedAction]) -> Result<(), SimError> {
        if self.state != SimLoopState::Suspended {
            return Err(SimError::Configuration(format!(
                "PlayerSubmit called in state {:?}, expected Suspended",
                self.state
            )));
        }

        if !actions.is_empty() {
            self.submitter.borrow_mut().submit_range(actions.to_vec());
        }
        self.state = SimLoopState::AwaitingAi;
        Ok(())
    }

    /// 等待 AI 战略完成 —— 返回是否有 AI 动作入队。
    /// 玩家已提交且 AI 已完成时立即返回。
    pub fn wait_for_strategic_completion(&mut self) -> Result<bool, SimError> {
        let Some(result) = self.strategic_result.take() else {
            return Ok(false);
        };
        if result.is_empty() {
            return Ok(false);
        }

        // BTreeMap → agentId 升序(稳定排序)
        for (_agent_id, actions) in result {
            if actions.is_empty() {
                continue;
            }
            self.submitter.borrow_mut().submit_range(actions);
        }
        Ok(true)
    }

    /// 完整 tick(无战略层的游戏)—— 一次性跑完五阶段。返回提交动作数。
    pub fn step(&mut self) -> Result<i32, SimError> {
        if self.state != SimLoopState::Running {
            return Err(SimError::Configuration(format!(
                "Step called in state {:?}",
                self.state
            )));
        }

        let tick = self.current_tick();
        let delivered = self.run_routing(tick);
        let views = self.run_perception(tick, &delivered);
        let n = self.run_tactical_decision(&views)?;
        self.run_impact()?;
        self.run_decay()?;
        Ok(n)
    }
}

/// 发件人列表(已去重、稳定排序)。
fn extract_senders(msgs: Option<&Vec<Rc<MessageEnvelope>>>) -> Vec<i32> {
    let Some(msgs) = msgs else { return Vec::new() };
    if msgs.is_empty() {
        return Vec::new();
    }
    let mut set: Vec<i32> = msgs.iter().map(|m| m.from).collect();
    set.sort_unstable();
    set.dedup();
    set
}

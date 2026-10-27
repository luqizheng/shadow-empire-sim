//! Bevy 插件 —— **本样板要讲的第一件事:引擎状态怎么放进 Bevy**。
//!
//! ## 为什么用 `NonSend` 而不是普通 Resource
//!
//! 引擎内核是**单线程确定性**的:内部共享靠 `Rc<RefCell<T>>`
//! (见 `rust/PORTING.md` 差异表 #12),而 Bevy 的普通 `Resource`
//! 要求 `Send + Sync` —— `Rc` 不满足。
//!
//! 三条路与本样板的选择:
//!
//! | 方案 | 结论 |
//! |---|---|
//! | 普通 `Resource` | **不可行** —— `Rc<RefCell<..>>` 不是 `Send` |
//! | `Local<T>` | **不可行** —— Bevy 的 `Local` 要求 `T: Send` |
//! | `NonSendMut<T>` | ✅ 本样板采用 —— 只要求 `T: 'static` |
//!
//! `NonSendMut` 的代价:访问它的系统是**独占**的(与其它系统冲突),
//! 且 Bevy 会在单线程上执行它。本样板的模拟因此天然是串行的 ——
//! 这恰好就是引擎要的确定性。
//!
//! ## 数据流
//!
//! ```text
//!   NonSendMut<SimState>   引擎 + 游戏状态的唯一持有者(非 Send)
//!          │ step 系统独占访问
//!          ▼
//!   SimSnapshot(普通 Res)  纯数据投影:单位快照 + tick + 统计
//!          │ sync_to_ecs 只读
//!          ▼
//!   Bevy ECS              UnitView 组件(x / y / hp / side / alive)
//! ```
//!
//! 引擎状态**从不**进入 Bevy 的普通资源 —— ECS 拿到的只是快照。

use std::cell::RefCell;
use std::collections::BTreeMap;
use std::rc::Rc;

use bevy::app::{App, Plugin, PostUpdate};
use bevy::ecs::component::Component;
use bevy::ecs::resource::Resource;
use bevy::prelude::*;

use shadow_empire_sim::core::impact_pipeline::ImpactPipeline;
use shadow_empire_sim::core::sim_loop::{SharedActionSubmitter, SharedEventRouter, SimLoop};
use shadow_empire_sim::decision::action_submitter::{ActionSubmitter, ResolvedAction};
use shadow_empire_sim::decision::agent::AgentHandle;
use shadow_empire_sim::decision::registry::{AgentRegistry, SharedAgentRegistry};
use shadow_empire_sim::events::perception::TickScopedViewCache;
use shadow_empire_sim::events::router::EventRouter;
use shadow_empire_sim::events::routing::InFlightQueue;
use shadow_empire_sim::world::sim_world::{SharedSimWorld, SimWorld};

use crate::climate::{self, Climate, Season, WeatherKind, KIND_AUTONOMY};
use crate::game::{GameMap, GameState, Side, Unit, UnitKind};
use crate::intent::{check_outcome, intent_phase, observe_phase, Outcome, UnitAgent};
use crate::seams::{
    BattleResolver, BattleRouter, BattleTranslator, NeverSuspend, UnitLookup, SEED, WORLD_AGENT_ID,
};

/// 模拟的完整状态(非 Send —— 因为引擎内部是 `Rc<RefCell<..>>`)。
pub struct SimState {
    /// 游戏侧工作集(单位位置 / 血量 / 信念)。
    pub game: Rc<RefCell<GameState>>,
    /// 引擎事实流(因果日志)。
    pub world: SharedSimWorld,
    /// 引擎事件路由(消息发 / 收的唯一路径)。
    pub router: SharedEventRouter,
    /// 动作队列(意图阶段提交、Impact 阶段取走)。
    pub submitter: SharedActionSubmitter,
    /// 引擎编排(Routing / Impact / Decay 三段)。
    pub loop_: SimLoop,
    /// 主体注册表(投递到手主体时按 id 找 agent)。
    pub registry: SharedAgentRegistry,
    /// 气候状态机(世界自治的一支;translator/resolver 与本相位共享同一句柄)。
    pub climate: Rc<RefCell<Climate>>,
    /// 结局。
    pub outcome: Outcome,
    /// 已跑 tick 数。
    pub ticks: u32,
}

/// 单位在 ECS 里的投影组件(纯数据,给渲染 / UI 用)。
#[derive(Component, Debug, Clone)]
pub struct UnitView {
    pub unit_id: i32,
    pub x: i32,
    pub y: i32,
    pub hp: f32,
    pub side: Side,
    pub alive: bool,
}

/// 引擎状态投给 ECS 的纯数据快照(普通 Resource —— `Send + Sync` 可满足)。
#[derive(Resource, Debug, Clone, Default)]
pub struct SimSnapshot {
    pub tick: u32,
    pub units: Vec<UnitView>,
    pub outcome: Outcome,
    pub facts: usize,
    pub delivered_last_tick: usize,
    pub reports_last_tick: usize,
    /// 当季(tick 的纯函数)与当前天气(物理真相)。
    pub season: Season,
    pub weather: WeatherKind,
}

/// Bevy 里标记"这是一个单位"的组件。
#[derive(Component, Debug, Clone)]
pub struct SimUnit;

// ============================================================================
// 装配
// ============================================================================

/// 初始阵型(游戏内容 —— 引擎不认识"单位""格子")。
fn initial_units(width: i32, _height: i32) -> Vec<Unit> {
    vec![
        Unit::new(1, Side::Player, UnitKind::Rider, 1, 2),
        Unit::new(2, Side::Player, UnitKind::Foot, 1, 4),
        Unit::new(3, Side::Player, UnitKind::Archer, 2, 3),
        Unit::new(4, Side::Enemy, UnitKind::Rider, width - 2, 2),
        Unit::new(5, Side::Enemy, UnitKind::Foot, width - 2, 4),
        Unit::new(6, Side::Enemy, UnitKind::Archer, width - 3, 3),
    ]
}

/// 装配整套模拟(引擎 + 游戏),返回非 Send 状态。用默认种子 `SEED`。
pub fn build_sim(width: i32, height: i32) -> SimState {
    build_sim_seeded(SEED, width, height)
}

/// 带种子的装配 —— 跨语言对拍时用 C# 侧用过的同一颗种子整场复现。
pub fn build_sim_seeded(seed: i32, width: i32, height: i32) -> SimState {
    let game = Rc::new(RefCell::new(GameState::new(
        GameMap::new(width, height),
        initial_units(width, height),
    )));

    // ---- 引擎组件(栈二:SimWorld + EventRouter + ImpactPipeline + SimLoop)----
    let world: SharedSimWorld = Rc::new(RefCell::new(SimWorld::new(seed)));
    let in_flight = InFlightQueue::new(Rc::clone(&world));
    let planner = Rc::new(BattleRouter::new(Rc::clone(&game), seed, 1, 3));
    let router: SharedEventRouter = Rc::new(RefCell::new(EventRouter::new(
        Rc::clone(&world),
        in_flight,
        planner,
        seed,
    )));

    let submitter: SharedActionSubmitter = Rc::new(RefCell::new(ActionSubmitter::new()));

    // 气候状态机:分域流 "(seed, world.climate)" —— 与 C# WarCore 同流名,
    // 于是同种子必得同一串天气(跨语言一致性由集成测试钉死)。
    let climate = Rc::new(RefCell::new(Climate::new(seed)));

    let impact = ImpactPipeline::new(
        Rc::clone(&world),
        Rc::new(BattleTranslator::new(Rc::clone(&game), Rc::clone(&climate))),
        Rc::new(BattleResolver::new(Rc::clone(&game), Rc::clone(&climate))),
        Rc::new(UnitLookup::new(Rc::clone(&game))),
    );

    // ---- 主体(每个单位一个;注册表要求 id 唯一)----
    let agents: Vec<AgentHandle> = {
        // 先取 id 快照再写回 —— 不能在持有 game.borrow() 时 borrow_mut()
        let ids: Vec<i32> = game
            .borrow()
            .live_units()
            .into_iter()
            .map(|u| u.id)
            .collect();
        let mut v = Vec::with_capacity(ids.len());
        for id in ids {
            // 持续指令:向地图中央推进(部署时的既定目标 —— 与"是否听说敌人"无关)
            let objective = {
                let g = game.borrow();
                let u = g.find_unit(id).expect("单位存在");
                let cx = g.map.width / 2;
                let cy = u.y;
                Some((cx, cy))
            };
            let state = Rc::new(RefCell::new(crate::game::AgentState {
                objective,
                ..Default::default()
            }));
            game.borrow_mut().agent_states.insert(id, Rc::clone(&state));
            v.push(Rc::new(RefCell::new(UnitAgent::new(
                id,
                state,
                shadow_empire_sim::rng::SimRng::new(seed, Some(&format!("agent.{id}.tactical"))),
            ))) as AgentHandle);
        }
        v
    };

    let registry: SharedAgentRegistry = Rc::new(RefCell::new(
        AgentRegistry::new(
            agents,
            &shadow_empire_sim::decision::agent::DefaultSimLoopConfig::default(),
        )
        .expect("主体 id 唯一"),
    ));

    let loop_ = SimLoop::new(
        Rc::clone(&world),
        Rc::clone(&router),
        Rc::clone(&registry),
        Rc::clone(&submitter),
        Rc::new(TickScopedViewCache::new()),
        Rc::new(NeverSuspend),
        None, // 无战略层:单机战棋不需要 LLM
        BTreeMap::new(),
        Some(impact),
    );

    SimState {
        game,
        world,
        router,
        submitter,
        loop_,
        registry: Rc::clone(&registry),
        climate,
        outcome: Outcome::Undecided,
        ticks: 0,
    }
}

// ============================================================================
// 模拟一步
// ============================================================================

/// 推进一个 tick —— 顺序与 C# WarCore 的 `Battle.Step()` 同构。
///
/// ① 路由 → ② 察觉 → ③ 世界自治(气候) → ④ 意图 → ⑤ 影响 → ⑥ 衰变
/// (补给漂移一段本样板仍缺 —— 与 C# 的差异照旧,见 `rust/PORTING.md`。)
pub fn step_sim(state: &mut SimState) -> Result<SimSnapshot, shadow_empire_sim::error::SimError> {
    let tick = state.world.borrow().current_tick();

    // ---- ① 路由:引擎按稳定序把到期消息交给主体 ----
    let delivered = state.loop_.run_routing(tick);
    let delivered_count: usize = delivered.values().map(|v| v.len()).sum();

    // 感知入口 —— 主体更新信念的唯一通道(引擎的投递台账保证至多一次)
    for (agent_id, envelopes) in &delivered {
        let Some(agent) = state.registry.borrow().get(*agent_id) else {
            continue;
        };
        for env in envelopes {
            agent.borrow_mut().on_perception(
                &shadow_empire_sim::decision::agent::PerceptionEvent {
                    tick,
                    body: shadow_empire_sim::decision::agent::PerceptionBody::Envelope(env),
                },
            );
        }
    }

    // ---- ② 察觉:物理全知的眼睛。看见不等于知道:要发消息,消息要走路 ----
    // 雨雪蔽目:视野 -1,最低 1(贴脸总看得见)。与 C# 同序 —— 察觉先于变天。
    let weather_now = state.climate.borrow().current();
    let sight = (4 - climate::climate_rules::sight_penalty(weather_now)).max(1);
    let reports = observe_phase(&state.game, &state.router, tick, sight)?;

    // ---- ③ 世界自治(气候):天先变,再谈意图。变了才下单,不变连动作都不产生 ----
    if let Some((weather, _desc)) = state.climate.borrow_mut().consider(tick) {
        use shadow_empire_sim::decision::action_submitter::ActionSubmitterFace;

        state
            .submitter
            .borrow_mut()
            .submit_range(vec![ResolvedAction {
                action_id: 0,
                agent_id: WORLD_AGENT_ID,
                seq: 0, // 提交器按入队序重排(与意图动作同一约定)
                schema: crate::seams::schema::CLIMATE.to_string(),
                payload: Some(weather.ordinal().to_string()),
            }]);

        // 广播:全员可感,下一刻送达 —— 「感到天变」与目击报告的时差同构。
        // 全灭时没有收件人,EventRouter::send 会抛错 —— 天还在变,但没人需要知道。
        if !state.game.borrow().live_units().is_empty() {
            state.router.borrow_mut().send(
                WORLD_AGENT_ID,
                KIND_AUTONOMY,
                climate::pack_weather(weather),
                shadow_empire_sim::events::envelope::TrustLevel::High,
                shadow_empire_sim::world::fact::CauseRef::NONE,
            )?;
        }
    }

    // ---- ④ 意图:AI 只看私有信念 ----
    intent_phase(&state.game, &state.submitter, tick);

    // ---- ⑤ 影响:全部动作在同一批里结算 ----
    let facts = state.loop_.run_impact()?;

    // ---- ⑥ 衰变:引擎推进 tick ----
    state.loop_.run_decay()?;

    state.ticks += 1;
    state.outcome = check_outcome(&state.game.borrow());

    Ok(snapshot_of(state, delivered_count, reports, facts.len()))
}

/// 生成 ECS 快照(纯数据)。
fn snapshot_of(state: &SimState, delivered: usize, reports: usize, facts: usize) -> SimSnapshot {
    let game = state.game.borrow();
    let tick = state.world.borrow().current_tick();
    let climate = state.climate.borrow();
    SimSnapshot {
        tick: state.ticks,
        units: game
            .units
            .iter()
            .map(|u| UnitView {
                unit_id: u.id,
                x: u.x,
                y: u.y,
                hp: u.hp,
                side: u.side,
                alive: u.alive,
            })
            .collect(),
        outcome: state.outcome,
        facts,
        delivered_last_tick: delivered,
        reports_last_tick: reports,
        season: climate::climate_rules::season_of(tick),
        weather: climate.current(),
    }
}

// ============================================================================
// Bevy 侧:系统与插件
// ============================================================================

/// 独占系统:推进一个 tick,并把快照写进普通资源。
fn step_system(
    mut sim: bevy::ecs::system::NonSendMut<SimState>,
    mut snapshot: ResMut<SimSnapshot>,
) {
    let snap = match step_sim(&mut sim) {
        Ok(s) => s,
        Err(err) => {
            // 不静默降级(硬约束 5):模拟失败必须响亮
            panic!("模拟推进失败: {err}");
        }
    };
    *snapshot = snap;
}

/// 把快照同步到 ECS(单位实体 + 位置组件)。
fn sync_to_ecs(
    snapshot: Res<SimSnapshot>,
    mut units: Query<(Entity, &mut UnitView), With<SimUnit>>,
) {
    for (_entity, mut view) in &mut units {
        if let Some(fresh) = snapshot.units.iter().find(|u| u.unit_id == view.unit_id) {
            view.x = fresh.x;
            view.y = fresh.y;
            view.hp = fresh.hp;
            view.alive = fresh.alive;
        }
    }
}

/// 首次运行时按快照生成 ECS 单位实体。
fn spawn_units(snapshot: Res<SimSnapshot>, mut commands: Commands, mut spawned: Local<bool>) {
    if *spawned {
        return;
    }
    *spawned = true;
    for u in &snapshot.units {
        commands.spawn((
            SimUnit,
            UnitView {
                unit_id: u.unit_id,
                x: u.x,
                y: u.y,
                hp: u.hp,
                side: u.side,
                alive: u.alive,
            },
        ));
    }
}

/// 引擎接入 Bevy 的插件。
pub struct ShadowEmpireSimPlugin {
    pub width: i32,
    pub height: i32,
}

impl Plugin for ShadowEmpireSimPlugin {
    fn build(&self, app: &mut App) {
        let state = build_sim(self.width, self.height);
        let snapshot = snapshot_of(&state, 0, 0, 0);

        // 非 Send 资源:引擎状态只在这里活着
        app.insert_non_send(state);
        // 普通资源:纯数据投影
        app.insert_resource(snapshot);

        app.add_systems(PostUpdate, (spawn_units, step_system, sync_to_ecs).chain());
    }
}

/// 便捷构造:带插件的 App。
pub fn build_app(width: i32, height: i32) -> App {
    let mut app = App::new();
    app.add_plugins(ShadowEmpireSimPlugin { width, height });
    app
}

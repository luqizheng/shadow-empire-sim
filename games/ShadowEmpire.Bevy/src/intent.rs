//! 察觉与意图 —— 本样板要讲的第三件事:**看见 ≠ 知道**。
//!
//! 两条纪律(承 C# `verify/ShadowEmpire.WarCore`):
//!   1. **察觉是物理全知的**:观察者能看见射程内的敌人 —— 但看见不等于知道,
//!      要让同伴知道,消息必须走引擎的消息路径(于是有延迟、可信度差异、
//!      甚至在路上被撤回)。
//!   2. **意图只用私有信念**:AI 决策读的是自己的 `beliefs`,不是真地图。
//!      信念**只能**由投递更新(感知入口)—— 这条通道不可绕过。
//!
//! 于是形成:真实位置 → 察觉(全知)→ 报告(消息,有延迟)→ 信念(受限)
//!          → 意图(基于信念)→ 动作(引擎翻译)→ 结算(规则)→ 事实(入史)。

use std::cell::RefCell;
use std::rc::Rc;

use shadow_empire_sim::core::enums::EventSource;
use shadow_empire_sim::decision::action_submitter::ResolvedAction;
use shadow_empire_sim::decision::agent::{Agent, BehaviorCatalog, PerceptionBody, PerceptionEvent};
use shadow_empire_sim::events::envelope::{PayloadRef, TrustLevel};
use shadow_empire_sim::rng::SimRng;
use shadow_empire_sim::world::fact::CauseRef;

use crate::game::{AgentState, Belief, GameState, Side, Unit, UnitKind};
use crate::seams::schema;

/// 消息种类(游戏侧约定)。
pub const KIND_CONTACT: &str = "contact";
/// 载荷模式(游戏侧约定;引擎不解析载荷)。
pub const PAYLOAD_CONTACT: &str = "contact.v1";

/// 目击报告的载荷编码 —— 把 (x, y) 塞进 `PayloadRef.content_id`。
///
/// `PayloadRef` 的设计本意就是"引擎不解析载荷、调用方自己查表":
/// 这里用 (x<<32 | y) 的位打包,引擎全程不碰。y 取 16 位够用(地图 ≤ 64 宽)。
pub fn pack_contact(x: i32, y: i32) -> PayloadRef {
    let packed = ((x as i64) << 32) | (y as u32 as i64);
    PayloadRef {
        schema: PAYLOAD_CONTACT.to_string(),
        content_id: packed,
        size_bytes: 8,
    }
}

/// 载荷解码(只有游戏侧能解)。
pub fn unpack_contact(payload: &PayloadRef) -> Option<(i32, i32)> {
    if payload.schema != PAYLOAD_CONTACT {
        return None;
    }
    let x = (payload.content_id >> 32) as i32;
    let y = (payload.content_id as u32) as i32;
    Some((x, y))
}

/// 一个主体(单位)的引擎侧适配。
///
/// 主体只持有自己的 id / 私有状态 / 域流 —— 引擎侧看不到真地图。
pub struct UnitAgent {
    id: i32,
    state: Rc<RefCell<AgentState>>,
    rng: SimRng,
    catalog: BehaviorCatalog,
    /// 本 tick 收到的消息数(诊断用)。
    pub received: std::cell::Cell<i32>,
}

impl UnitAgent {
    pub fn new(id: i32, state: Rc<RefCell<AgentState>>, rng: SimRng) -> Self {
        UnitAgent {
            id,
            state,
            rng,
            catalog: BehaviorCatalog::default(),
            received: std::cell::Cell::new(0),
        }
    }
}

impl Agent for UnitAgent {
    fn id(&self) -> i32 {
        self.id
    }

    fn catalog(&self) -> &BehaviorCatalog {
        &self.catalog
    }

    fn rng_stream(&self) -> &SimRng {
        &self.rng
    }

    /// 感知入口 —— **信念更新的唯一通道**。
    ///
    /// 走到这里的东西一定是引擎投递的消息副本(有到达 tick、有可信度)。
    /// 主体从信封的载荷解出目击点,写进自己的信念。
    fn on_perception(&mut self, evt: &PerceptionEvent) {
        self.received.set(self.received.get() + 1);

        let PerceptionBody::Envelope(env) = evt.body else {
            // 栈一形状(事件 + 副本)在本样板里不出现 —— 战棋走栈二
            return;
        };

        // 信念入口只收认识的东西:先试目击报告,再试气候广播,都不认识才丢。
        if let Some((x, y)) = unpack_contact(&env.payload) {
            let trust = match env.trust {
                TrustLevel::High => 1.0,
                TrustLevel::Medium => 0.5,
                TrustLevel::Low => 0.2,
            };

            self.state.borrow_mut().note(Belief {
                x,
                y,
                seen_at_tick: evt.tick,
                trust,
            });
            return;
        }

        if let Some(w) = crate::climate::unpack_weather(&env.payload) {
            self.state.borrow_mut().felt = Some((w, evt.tick));
        }
    }

    /// 意图入口 —— 本样板**不**用它(游戏自己驱动意图相位,见 `intent_phase`)。
    fn tick_intent(&mut self, _tick: i32) {}
}

// ============================================================================
// 察觉相位
// ============================================================================

/// 目击 → 报告。走引擎的消息路径,所以报告会有延迟、会有可信度差异,
/// 而报告在路上那几刻,被看见的那个单位已经动了。
///
/// `reports` 返回本 tick 发出的报告数(诊断用)。
pub fn observe_phase(
    game: &Rc<RefCell<GameState>>,
    router: &Rc<RefCell<shadow_empire_sim::events::router::EventRouter>>,
    _tick: i32,
    sight: i32,
) -> Result<usize, shadow_empire_sim::error::SimError> {
    let observers: Vec<Unit> = game.borrow().live_units().into_iter().cloned().collect();
    let mut reports = 0;

    for obs in &observers {
        let foe_side = obs.side.other();
        let foes: Vec<Unit> = game
            .borrow()
            .live_units()
            .into_iter()
            .filter(|u| u.side == foe_side)
            .cloned()
            .collect();

        for foe in &foes {
            let d = obs.distance_to(foe);
            if d > sight {
                continue;
            }

            // 相邻目击 = High(亲见),远距离目击 = Medium(转述)
            let trust = if d <= 1 {
                TrustLevel::High
            } else {
                TrustLevel::Medium
            };

            router.borrow_mut().send(
                obs.id,
                KIND_CONTACT,
                pack_contact(foe.x, foe.y),
                trust,
                CauseRef::NONE,
            )?;
            reports += 1;
        }
    }

    game.borrow_mut().last_reports = reports;
    Ok(reports)
}

// ============================================================================
// 意图相位
// ============================================================================

/// 该单位本 tick 该做什么 —— **只看自己的信念**。
///
/// 决策规则(刻意简单,但可玩):
///   1. 有新鲜信念且在射程内 → 开火(打 believed 的那个点)
///   2. 否则朝最近的信念方向迈一步
///   3. 什么都没有 → 原地驻守
pub fn decide_action(unit: &Unit, state: &AgentState, tick: i32) -> ResolvedAction {
    let belief = state
        .freshest_belief()
        .filter(|b| tick - b.seen_at_tick <= 4);

    // ① 有新鲜信念且够得着 → 开火
    if let Some(b) = belief {
        let d = (unit.x - b.x).abs().max((unit.y - b.y).abs());
        if d <= unit.kind.range() {
            return ResolvedAction {
                action_id: 0,
                agent_id: unit.id,
                seq: 0,
                schema: schema::FIRE.to_string(),
                payload: Some(format!("{},{}", b.x, b.y)),
            };
        }
        // 够不着 → 朝信念方向推进
        return march_towards(unit, b.x, b.y);
    }

    // ② 没有信念 → 兑现**持续指令**(朝既定方向推进)
    //    承 C# WarCore 的「玩家持续指令每 tick 兑现一次」:单位不会因为
    //    "还没听说敌人"就原地不动 —— 它按部署时的既定目标推进。
    if let Some((tx, ty)) = state.objective {
        return march_towards(unit, tx, ty);
    }

    // ③ 既无信念也无指令 → 原地驻守
    ResolvedAction {
        action_id: 0,
        agent_id: unit.id,
        seq: 0,
        schema: schema::HOLD.to_string(),
        payload: None,
    }
}

/// 朝目标点迈一步(取差值较大的主轴 —— 避免斜着走)。
fn march_towards(unit: &Unit, tx: i32, ty: i32) -> ResolvedAction {
    let dx = tx - unit.x;
    let dy = ty - unit.y;
    let (sx, sy) = if dx.abs() >= dy.abs() {
        (dx.signum(), 0)
    } else {
        (0, dy.signum())
    };
    ResolvedAction {
        action_id: 0,
        agent_id: unit.id,
        seq: 0,
        schema: schema::MARCH.to_string(),
        payload: Some(format!("{sx},{sy}")),
    }
}

/// 意图相位 —— 每个存活单位各出一个动作,全部进同一个动作队列。
///
/// **纪律**:玩家的动作与 AI 的动作进**同一个** `ActionSubmitter`,
/// 由引擎的 `ImpactPipeline` 按 (seq, agentId, schema) 全序结算。
pub fn intent_phase(
    game: &Rc<RefCell<GameState>>,
    submitter: &Rc<RefCell<shadow_empire_sim::decision::action_submitter::ActionSubmitter>>,
    tick: i32,
) -> usize {
    use shadow_empire_sim::decision::action_submitter::ActionSubmitterFace;

    let units: Vec<Unit> = game.borrow().live_units().into_iter().cloned().collect();
    let mut actions = Vec::with_capacity(units.len());

    for u in &units {
        let state = game
            .borrow()
            .agent_states
            .get(&u.id)
            .cloned()
            .unwrap_or_else(|| Rc::new(RefCell::new(AgentState::default())));
        // 只读借用信念快照(避免与主体的写入借用冲突)
        let snapshot = state.borrow().clone();
        actions.push(decide_action(u, &snapshot, tick));
    }

    let n = actions.len();
    submitter.borrow_mut().submit_range(actions);
    n
}

/// 战斗结局。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum Outcome {
    #[default]
    Undecided,
    PlayerWins,
    EnemyWins,
    /// 同归于尽 —— 双方都全灭时**不能**判成某一方胜利。
    Draw,
}

/// 判定结局(某方全灭即定)。
///
/// **双方同灭 = 平局** —— 先判"敌方全灭"会把同归于尽误报成某方胜利。
pub fn check_outcome(game: &GameState) -> Outcome {
    let player_dead = game.side_defeated(Side::Player);
    let enemy_dead = game.side_defeated(Side::Enemy);
    match (player_dead, enemy_dead) {
        (false, false) => Outcome::Undecided,
        (true, true) => Outcome::Draw,
        (true, false) => Outcome::EnemyWins,
        (false, true) => Outcome::PlayerWins,
    }
}

/// 单位类型的视野(游戏规则)。
pub fn sight_of(kind: UnitKind) -> i32 {
    match kind {
        UnitKind::Rider => 3,
        UnitKind::Foot => 2,
        UnitKind::Archer => 4,
    }
}

/// 供文档引用:引擎的 `EventSource` 在本样板里怎么用。
pub fn source_for(side: Side) -> EventSource {
    match side {
        Side::Player => EventSource::Player,
        Side::Enemy => EventSource::ThirdParty,
    }
}

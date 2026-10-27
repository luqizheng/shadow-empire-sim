//! 引擎接缝的**游戏侧实现** —— 本样板要讲的第二件事。
//!
//! 引擎提供管道与契约,判定权全在这里(硬约束 4「判定权在调用方」):
//! * [`ActionTranslator`] —— 动作 → 冲击事件(**这一步持有真相**:世界里那格站着谁,只有它知道)
//! * [`ImpactResolver`]  —— 冲击 → 结算结果(战斗与移动的全部规则)
//! * [`TargetLookup`]     —— 主体 id → 目标对象
//! * [`RoutePlanner`]     —— 消息的收件人裁决 + 拉取(本样板让引擎的 InFlightQueue 兜底)
//! * [`StrategicCadence`] —— 战略层节奏(本样板永不开朝会)
//!
//! 接缝纪律(S-3):引擎**不提供默认实现** —— 下面每一个都是游戏侧自己写的。

use std::cell::RefCell;
use std::rc::Rc;

use shadow_empire_sim::core::impact_pipeline::{ActionTranslator, ImpactResolver, TargetLookup};
use shadow_empire_sim::core::impact_types::{FieldChange, ImpactEvent, ImpactResult};
use shadow_empire_sim::core::sim_loop::StrategicCadence;
use shadow_empire_sim::core::target::{Target, TargetHandle};
use shadow_empire_sim::events::envelope::MessageEnvelope;
use shadow_empire_sim::events::routing::{RoutePlanner, RoutedRecipient};
use shadow_empire_sim::world::sim_world::WorldView;

use crate::climate::{self, parse_weather, Climate};
use crate::game::{GameState, Side, Unit, UnitKind};

/// 动作 schema(游戏侧约定;引擎不解析)。
pub mod schema {
    /// 朝 (dx,dy) 走一步。
    pub const MARCH: &str = "march.v1";
    /// 向 (x,y) 开火。
    pub const FIRE: &str = "fire.v1";
    /// 原地驻守(什么都不做,占一个 tick 的动作位)。
    pub const HOLD: &str = "hold.v1";
    /// 天气翻转 —— 世界自治给的。载荷是 weather 序数(C# WarCore 同款)。
    pub const CLIMATE: &str = "climate.v1";
}

/// 冲击类型(游戏侧约定;引擎不解释数值)。
pub mod impact_type {
    pub const MARCH: i32 = 1;
    /// 命中:冲击落在敌方单位上。
    pub const FIRE: i32 = 2;
    pub const HOLD: i32 = 3;
    /// 射空:那一格没有敌人 —— 冲击不造成伤害(只是白费一次机会)。
    ///
    /// 为什么单独一档:命中与射空的**结算后果不同**(前者扣血,后者不扣)。
    /// 引擎不认识这两个数,只把 kind 原样透传给 resolver —— 判定权在游戏侧。
    pub const FIRE_MISS: i32 = 4;
    /// 天气翻转:打在河界锚点上(C# WarCore `ImpactType.Climate = 7` 同值)。
    pub const CLIMATE: i32 = 7;
}

/// 字段名(游戏侧约定;引擎只按键写事实,不解释)。
pub mod field {
    pub const X: &str = "x";
    pub const Y: &str = "y";
    pub const HP: &str = "hp";
    /// 天气(打在河界锚点 900 上,全图一份)。
    pub const WEATHER: &str = "weather";
}

/// 「河界」伪目标 id:天气翻转打在它身上(C# `Rules.MapAgentId` 同值)。
pub const MAP_AGENT_ID: i32 = 900;
/// 世界自治事件的发件人 id —— 引擎允许 from=0 表示内部触发。
pub const WORLD_AGENT_ID: i32 = 0;

// ============================================================================
// ① 动作 → 冲击事件
// ============================================================================

/// 翻译接缝。**这一步持有真相**:世界里那格子上站着谁,只有它知道。
///
/// 纪律:AI 侧永远不许走这条路 —— AI 只能通过消息形成信念,
/// 然后提交"意图"由本接缝翻译。这条分界让"物理全知、玩家无知"成立。
pub struct BattleTranslator {
    game: Rc<std::cell::RefCell<GameState>>,
    climate: Rc<RefCell<Climate>>,
}

impl BattleTranslator {
    pub fn new(game: Rc<std::cell::RefCell<GameState>>, climate: Rc<RefCell<Climate>>) -> Self {
        BattleTranslator { game, climate }
    }
}

impl ActionTranslator for BattleTranslator {
    fn translate(
        &self,
        action: &shadow_empire_sim::decision::action_submitter::ResolvedAction,
        _view: &WorldView,
    ) -> Result<Option<ImpactEvent>, String> {
        let game = self.game.borrow();
        let shooter = game.find_unit(action.agent_id);

        match action.schema.as_str() {
            schema::MARCH => {
                // 载荷 = "dx,dy"
                // 步长在**结算**时解析(规则在 resolver 侧);这里只校验载荷可解析
                parse_step(action.payload.as_deref())
                    .ok_or_else(|| format!("march 载荷无法解析: {:?}", action.payload))?;
                Ok(Some(ImpactEvent {
                    kind: impact_type::MARCH,
                    target_id: action.agent_id.to_string(),
                    intensity: 1.0,
                    source: source_of(shooter),
                    tick_number: 0,
                    description: action.payload.clone(),
                    ..ImpactEvent::default()
                }))
            }
            schema::FIRE => {
                // 载荷 = "x,y"
                let (x, y) = parse_point(action.payload.as_deref())
                    .ok_or_else(|| format!("fire 载荷无法解析: {:?}", action.payload))?;
                let side = shooter.map_or(Side::Player, |u| u.side);
                // 命中 → 冲击落在敌方单位上;射空 → 单独一档(不造成伤害)
                let victim = game.enemy_at(side, x, y);
                let (target_id, kind) = match victim {
                    Some(v) => (v.id, impact_type::FIRE),
                    None => (action.agent_id, impact_type::FIRE_MISS),
                };
                // 弓弦怕潮更怕冻 —— 天候修正表在 climate_rules(内容,不进引擎)。
                let weather = self.climate.borrow().current();
                let intensity = shooter.map_or(0.0, |u| {
                    u.kind.atk() + climate::climate_rules::atk_penalty(u.kind, weather)
                });
                Ok(Some(ImpactEvent {
                    kind,
                    target_id: target_id.to_string(),
                    intensity,
                    source: source_of(shooter),
                    tick_number: 0,
                    description: action.payload.clone(),
                    ..ImpactEvent::default()
                }))
            }
            schema::CLIMATE => {
                // 天气翻转:和地形同款的世界自治 —— 打在河界锚点上。
                parse_weather(action.payload.as_deref())
                    .ok_or_else(|| format!("climate 载荷无法解析: {:?}", action.payload))?;
                Ok(Some(ImpactEvent {
                    kind: impact_type::CLIMATE,
                    target_id: MAP_AGENT_ID.to_string(),
                    intensity: 0.0,
                    source: shadow_empire_sim::core::enums::EventSource::WorldAutonomy,
                    tick_number: 0,
                    description: action.payload.clone(),
                    ..ImpactEvent::default()
                }))
            }
            schema::HOLD => Ok(None), // 不需结算
            other => Err(format!(
                "未知动作 schema '{other}' —— 引擎不解析,是本样板的约定写错了"
            )),
        }
    }
}

fn source_of(unit: Option<&Unit>) -> shadow_empire_sim::core::enums::EventSource {
    use shadow_empire_sim::core::enums::EventSource;
    match unit {
        None => EventSource::SimEngineTrigger,
        Some(u) if u.side == Side::Player => EventSource::Player,
        Some(_) => EventSource::ThirdParty,
    }
}

fn parse_step(payload: Option<&str>) -> Option<(i32, i32)> {
    let (a, b) = payload?.split_once(',')?;
    Some((a.trim().parse().ok()?, b.trim().parse().ok()?))
}

fn parse_point(payload: Option<&str>) -> Option<(i32, i32)> {
    parse_step(payload)
}

// ============================================================================
// ② 冲击 → 结算结果
// ============================================================================

/// 战斗与移动的全部规则。引擎不持有其中任何一条。
pub struct BattleResolver {
    game: Rc<std::cell::RefCell<GameState>>,
    climate: Rc<RefCell<Climate>>,
}

impl BattleResolver {
    pub fn new(game: Rc<std::cell::RefCell<GameState>>, climate: Rc<RefCell<Climate>>) -> Self {
        BattleResolver { game, climate }
    }
}

impl ImpactResolver for BattleResolver {
    fn apply_impact(
        &self,
        target: &TargetHandle,
        impact: &ImpactEvent,
    ) -> Result<ImpactResult, String> {
        let mut game = self.game.borrow_mut();
        let target_id: i32 = target
            .id()
            .parse()
            .map_err(|_| "目标 id 不是数字".to_string())?;

        match impact.kind {
            impact_type::MARCH => self.march(&mut game, target_id, impact),
            impact_type::FIRE => self.fire(&mut game, target_id, impact),
            impact_type::CLIMATE => self.climate_flip(impact),
            impact_type::FIRE_MISS => Ok(ImpactResult {
                target_id: Some(target.id().to_string()),
                verdict: Some("射空 —— 那一格没有敌人".into()),
                kind: impact.kind,
                ..ImpactResult::default()
            }),
            impact_type::HOLD => Ok(ImpactResult {
                target_id: Some(target.id().to_string()),
                verdict: Some("驻守".into()),
                kind: impact.kind,
                ..ImpactResult::default()
            }),
            other => Err(format!("未知冲击类型 {other}")),
        }
    }
}

impl BattleResolver {
    fn march(
        &self,
        game: &mut GameState,
        target_id: i32,
        impact: &ImpactEvent,
    ) -> Result<ImpactResult, String> {
        let mut changes = Vec::new();
        let verdict: String;

        let Some(idx) = game.units.iter().position(|u| u.id == target_id) else {
            return Ok(ImpactResult {
                target_id: Some(target_id.to_string()),
                verdict: Some("目标不存在".into()),
                kind: impact.kind,
                ..ImpactResult::default()
            });
        };

        if !game.units[idx].alive {
            verdict = "已阵亡".into();
        } else if let Some((dx, dy)) = parse_step(impact.description.as_deref()) {
            if dx == 0 && dy == 0 {
                verdict = "原地".into();
            } else {
                let (bx, by) = (game.units[idx].x, game.units[idx].y);
                let (nx, ny) = (bx + dx, by + dy);
                let side = game.units[idx].side;
                if !game.map.walkable(nx, ny) {
                    verdict = format!("→({nx},{ny}) 不可通行");
                } else if game.occupied_by_ally(side, nx, ny) {
                    verdict = format!("→({nx},{ny}) 有人");
                } else {
                    game.units[idx].x = nx;
                    game.units[idx].y = ny;
                    changes.push(FieldChange::new(field::X, bx as f32, nx as f32));
                    changes.push(FieldChange::new(field::Y, by as f32, ny as f32));
                    verdict = format!("({bx},{by}) → ({nx},{ny})");
                }
            }
        } else {
            verdict = "指令无法解析".into();
        }

        Ok(ImpactResult {
            target_id: Some(target_id.to_string()),
            changes,
            verdict: Some(verdict),
            kind: impact.kind,
            ..ImpactResult::default()
        })
    }

    fn fire(
        &self,
        game: &mut GameState,
        target_id: i32,
        impact: &ImpactEvent,
    ) -> Result<ImpactResult, String> {
        let mut changes = Vec::new();
        let verdict: String;

        let Some(idx) = game.units.iter().position(|u| u.id == target_id) else {
            return Ok(ImpactResult {
                target_id: Some(target_id.to_string()),
                verdict: Some("目标不存在".into()),
                kind: impact.kind,
                ..ImpactResult::default()
            });
        };

        if !game.units[idx].alive {
            verdict = "已阵亡".into();
        } else {
            let before = game.units[idx].hp;
            let after = (before - impact.intensity).max(0.0);
            game.units[idx].hp = after;
            if after <= 0.0 {
                game.units[idx].alive = false;
            }
            changes.push(FieldChange::new(field::HP, before, after));
            verdict = if after <= 0.0 {
                format!("命中 {:.0} —— 阵亡", impact.intensity)
            } else {
                format!("命中 {:.0} → 剩 {:.0}", impact.intensity, after)
            };
        }

        Ok(ImpactResult {
            target_id: Some(target_id.to_string()),
            changes,
            verdict: Some(verdict),
            kind: impact.kind,
            ..ImpactResult::default()
        })
    }

    /// 天气翻转:打在河界锚点(900)上,字段 `entities.900.weather`。
    ///
    /// before 取 `climate.committed`(已入史的值)—— 考虑期先变天,
    /// 结算期史才追上,同一 tick 内对齐。没变就不写行。
    fn climate_flip(&self, impact: &ImpactEvent) -> Result<ImpactResult, String> {
        let mut changes = Vec::new();

        let Some(next) = parse_weather(impact.description.as_deref()) else {
            return Ok(ImpactResult {
                target_id: Some(MAP_AGENT_ID.to_string()),
                verdict: Some("天气指令无法解析".into()),
                kind: impact.kind,
                ..ImpactResult::default()
            });
        };

        let before = self.climate.borrow().committed();
        let verdict = if next == before {
            "天气未变".to_string()
        } else {
            self.climate.borrow_mut().commit(next);
            changes.push(FieldChange::new(
                field::WEATHER,
                before.ordinal() as f32,
                next.ordinal() as f32,
            ));
            format!("天色 {} → {}", before.name(), next.name())
        };

        Ok(ImpactResult {
            target_id: Some(MAP_AGENT_ID.to_string()),
            changes,
            verdict: Some(verdict),
            kind: impact.kind,
            ..ImpactResult::default()
        })
    }
}

// ============================================================================
// ③ 主体 id → 目标
// ============================================================================

/// 主体 id → 目标对象的解析接缝。
pub struct UnitLookup {
    game: Rc<std::cell::RefCell<GameState>>,
}

impl UnitLookup {
    pub fn new(game: Rc<std::cell::RefCell<GameState>>) -> Self {
        UnitLookup { game }
    }
}

impl TargetLookup for UnitLookup {
    fn get(&self, agent_id: i32) -> Option<TargetHandle> {
        // 河界锚点:天气翻转这类"地图级"冲击的落点(不是单位,别去 units 里找)
        if agent_id == MAP_AGENT_ID {
            return Some(Rc::new(UnitTarget {
                id: MAP_AGENT_ID.to_string(),
            }) as TargetHandle);
        }
        let game = self.game.borrow();
        game.find_unit(agent_id).map(|u| {
            Rc::new(UnitTarget {
                id: u.id.to_string(),
            }) as TargetHandle
        })
    }
}

/// 只带 id 的目标(引擎只读 `id`,零 game-rule 字段依赖)。
struct UnitTarget {
    id: String,
}

impl Target for UnitTarget {
    fn id(&self) -> &str {
        &self.id
    }
}

// ============================================================================
// ④ 消息路由(收件人裁决)
// ============================================================================

/// 收件人裁决接缝 —— **必须注入**(引擎不提供默认路由策略)。
///
/// 本样板的规则:目击报告发给**敌方阵营的全部存活单位** —— 于是"我看见了
/// 敌人"这件事要走消息系统,会被路由延迟,也会被撤回。
pub struct BattleRouter {
    game: Rc<std::cell::RefCell<GameState>>,
    /// 世界种子(分域流的派生根)—— 由装配传入,不再是全局常量,
    /// 这样跨语言对拍可以用 C# --climate 用过的同一颗种子整场复现。
    seed: i32,
    /// 每个观察者一条持久的 dispatch 域流(同侧转报的延迟来源)。
    /// **必须持久**:每次调用新建会从同一初值开始,延迟恒等。
    dispatch_streams: RefCell<std::collections::HashMap<i32, shadow_empire_sim::rng::SimRng>>,
    /// 报告延迟区间(含端点)。
    pub delay_min: i32,
    pub delay_max: i32,
}

impl BattleRouter {
    pub fn new(
        game: Rc<std::cell::RefCell<GameState>>,
        seed: i32,
        delay_min: i32,
        delay_max: i32,
    ) -> Self {
        BattleRouter {
            game,
            seed,
            dispatch_streams: RefCell::new(std::collections::HashMap::new()),
            delay_min,
            delay_max,
        }
    }

    /// 该观察者的转报延迟(tick 数)—— 走 dispatch 域流。
    fn dispatch_delay(&self, observer_id: i32) -> i32 {
        let mut streams = self.dispatch_streams.borrow_mut();
        let stream = streams.entry(observer_id).or_insert_with(|| {
            shadow_empire_sim::rng::SimRng::new(self.seed, Some(&format!("dispatch.{observer_id}")))
        });
        // NextInt 是半开区间 [min, max),想要含 max 就得写 max+1
        stream.next_int(self.delay_min, self.delay_max + 1)
    }
}

/// 本样板的固定世界种子(确定性回放的前提)。
pub const SEED: i32 = 20261025;

impl RoutePlanner for BattleRouter {
    fn decide(&self, envelope: &MessageEnvelope, _view: &WorldView) -> Vec<RoutedRecipient> {
        let game = self.game.borrow();
        let Some(from) = game.find_unit(envelope.from) else {
            // 无来源(世界自治)→ 全图所有活着的单位都知道
            let mut all: Vec<RoutedRecipient> = game
                .live_units()
                .into_iter()
                .map(|u| RoutedRecipient {
                    to: u.id,
                    arrives_at: envelope.issued_at,
                    trust: envelope.trust,
                })
                .collect();
            all.sort_by_key(|r| r.to);
            return all;
        };

        let from_id = from.id;
        let from_side = from.side;

        // 目击报告:**只有同侧收**。
        //   * 自己 —— 立即(0 延迟)
        //   * 同侧他人 —— 按 dispatch 域流延迟 1~3 刻得知
        // 报告在路上那几刻,敌人已经动了 —— 整个战棋的张力就在这里。
        let mut recipients: Vec<RoutedRecipient> = game
            .live_units()
            .into_iter()
            .filter(|u| u.side == from_side)
            .map(|mate| {
                let delay = if mate.id == from_id {
                    0
                } else {
                    self.dispatch_delay(from_id)
                };
                RoutedRecipient {
                    to: mate.id,
                    arrives_at: envelope.issued_at + delay,
                    trust: envelope.trust,
                }
            })
            .collect();

        recipients.sort_by_key(|r| r.to);
        recipients
    }

    fn pull_for(&self, recipient: i32, at: i32, view: &WorldView) -> Vec<Rc<MessageEnvelope>> {
        // 本样板不需要自定义拉取(引擎 InFlightQueue 的默认实现足够)
        let _ = (recipient, at, view);
        Vec::new()
    }
}

// ============================================================================
// ⑤ 战略层节奏
// ============================================================================

/// 永不挂起 —— 单机战棋不需要朝会,也不需要 LLM 战略层。
pub struct NeverSuspend;

impl StrategicCadence for NeverSuspend {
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

/// 单位类型 → 引擎无关的数值查询辅助(给 Bevy 侧投影用)。
pub fn kind_label(kind: UnitKind) -> &'static str {
    match kind {
        UnitKind::Rider => "rider",
        UnitKind::Foot => "foot",
        UnitKind::Archer => "archer",
    }
}

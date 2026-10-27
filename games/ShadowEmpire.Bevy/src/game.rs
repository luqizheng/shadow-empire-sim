//! 游戏侧状态与规则 —— 「界河-lite」:两军对垒的小战棋。
//!
//! **分工边界**(承 C# `verify/ShadowEmpire.WarCore` 的同一纪律):
//! * 本文件持有**可变工作集**(单位位置 / 血量 / 存活)—— 规则与数值全在这里。
//! * 引擎持有**因果日志**(`SimWorld` 事实流)与**传播机制**(消息 / 路由 / 编排)。
//! * 引擎**不持有任何一条数值规则**,也不认识"单位""血量""格子"。
//!
//! 真相的三段切分(与 C# WarCore 同构):
//! * 工作集 —— 本文件的 `GameState`(可变,就地改)
//! * 因果日志 —— 引擎 `SimWorld` 的 append-only 事实流
//! * 派生视图 —— 引擎 `WorldView`(关系 / 主体私有字段,从事实流重算)

use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;

/// 阵营。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum Side {
    Player,
    Enemy,
}

impl Side {
    pub fn other(self) -> Side {
        match self {
            Side::Player => Side::Enemy,
            Side::Enemy => Side::Player,
        }
    }
}

/// 单位类型(决定血量 / 攻击 / 射程)。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum UnitKind {
    Rider,
    Foot,
    Archer,
}

impl UnitKind {
    pub fn hp(self) -> f32 {
        match self {
            UnitKind::Rider => 30.0,
            UnitKind::Foot => 40.0,
            UnitKind::Archer => 24.0,
        }
    }

    pub fn atk(self) -> f32 {
        match self {
            UnitKind::Rider => 9.0,
            UnitKind::Foot => 7.0,
            UnitKind::Archer => 11.0,
        }
    }

    /// 射程(切比雪夫距离)。
    pub fn range(self) -> i32 {
        match self {
            UnitKind::Rider => 1,
            UnitKind::Foot => 1,
            UnitKind::Archer => 3,
        }
    }
}

/// 一个单位(游戏侧的可变工作集条目)。
#[derive(Debug, Clone)]
pub struct Unit {
    pub id: i32,
    pub side: Side,
    pub kind: UnitKind,
    pub x: i32,
    pub y: i32,
    pub hp: f32,
    pub alive: bool,
    /// 本 tick 是否已行动(防同 tick 重复行动)。
    pub acted_this_tick: bool,
}

impl Unit {
    pub fn new(id: i32, side: Side, kind: UnitKind, x: i32, y: i32) -> Self {
        Unit {
            id,
            side,
            kind,
            x,
            y,
            hp: kind.hp(),
            alive: true,
            acted_this_tick: false,
        }
    }

    /// 切比雪夫距离(棋盘八向)。
    pub fn distance_to(&self, other: &Unit) -> i32 {
        (self.x - other.x).abs().max((self.y - other.y).abs())
    }
}

/// 网格地图(只记可通行性 —— 地形规则是游戏内容,引擎不认)。
#[derive(Debug, Clone)]
pub struct GameMap {
    pub width: i32,
    pub height: i32,
    blocked: Vec<bool>,
}

impl GameMap {
    pub fn new(width: i32, height: i32) -> Self {
        GameMap {
            width,
            height,
            blocked: vec![false; (width * height) as usize],
        }
    }

    pub fn walkable(&self, x: i32, y: i32) -> bool {
        if x < 0 || y < 0 || x >= self.width || y >= self.height {
            return false;
        }
        !self.blocked[(y * self.width + x) as usize]
    }

    pub fn block(&mut self, x: i32, y: i32) {
        if x >= 0 && y >= 0 && x < self.width && y < self.height {
            self.blocked[(y * self.width + x) as usize] = true;
        }
    }
}

/// 主体对**敌方**的私有信念 —— "我在 (x,y) 附近看见过一个敌人"。
///
/// 关键:信念**只能**由消息投递更新(感知入口),不能读真地图。
/// 这是"物理全知、玩家无知"的分界,也是消息机制存在的理由。
#[derive(Debug, Clone)]
pub struct Belief {
    pub x: i32,
    pub y: i32,
    pub seen_at_tick: i32,
    /// 消息可信度(High = 亲见 / Medium = 转述)。
    pub trust: f32,
}

/// 一个主体的私有状态(信念 + 自己的意图)。
#[derive(Debug, Clone, Default)]
pub struct AgentState {
    /// 已知敌方目击点(按位置去重)。
    pub beliefs: Vec<Belief>,
    /// 持续指令:每 tick 朝目标点走一步(玩家与 AI 同款)。
    pub objective: Option<(i32, i32)>,
    /// 最近感到的天候 `(天气, 抵达 tick)` —— 气候广播经消息抵达时更新。
    /// 天气影响的是物理结算(立刻生效),「感到」走消息、晚一刻;
    /// v1 只记录,给将来按体感行军的 AI 留口。
    pub felt: Option<(crate::climate::WeatherKind, i32)>,
}

impl AgentState {
    /// 收到一条目击报告 —— **信念的唯一更新入口**。
    pub fn note(&mut self, belief: Belief) {
        if let Some(existing) = self
            .beliefs
            .iter_mut()
            .find(|b| b.x == belief.x && b.y == belief.y)
        {
            // 同一位置的新消息:时间与可信度取更优者
            existing.seen_at_tick = existing.seen_at_tick.max(belief.seen_at_tick);
            existing.trust = existing.trust.max(belief.trust);
            return;
        }
        self.beliefs.push(belief);
    }

    /// 离我最近的已知敌人(按目击时间新鲜度优先,再按距离)。
    pub fn freshest_belief(&self) -> Option<&Belief> {
        self.beliefs
            .iter()
            .max_by_key(|b| (b.seen_at_tick, -b.x.abs() - b.y.abs()))
    }
}

/// 游戏状态(工作集)。
pub struct GameState {
    pub map: GameMap,
    pub units: Vec<Unit>,
    /// 按主体 id 索引的私有状态(与主体的 `Rc<RefCell<AgentState>>` 是同一份)。
    pub agent_states: HashMap<i32, Rc<RefCell<AgentState>>>,
    /// 本 tick 产生的消息条数(诊断用)。
    pub last_reports: usize,
}

impl GameState {
    pub fn new(map: GameMap, units: Vec<Unit>) -> Self {
        let mut agent_states = HashMap::new();
        for u in &units {
            agent_states.insert(u.id, Rc::new(RefCell::new(AgentState::default())));
        }
        GameState {
            map,
            units,
            agent_states,
            last_reports: 0,
        }
    }

    #[must_use]
    pub fn find_unit(&self, id: i32) -> Option<&Unit> {
        self.units.iter().find(|u| u.id == id)
    }

    #[must_use]
    pub fn live_units(&self) -> Vec<&Unit> {
        self.units.iter().filter(|u| u.alive).collect()
    }

    /// 该格子上是否有**敌方**单位(开火时判定命中用)。
    #[must_use]
    pub fn enemy_at(&self, side: Side, x: i32, y: i32) -> Option<&Unit> {
        self.units
            .iter()
            .find(|u| u.alive && u.side != side && u.x == x && u.y == y)
    }

    /// 该格子上是否已被自己人占据(移动阻挡)。
    #[must_use]
    pub fn occupied_by_ally(&self, side: Side, x: i32, y: i32) -> bool {
        self.units
            .iter()
            .any(|u| u.alive && u.side == side && u.x == x && u.y == y)
    }

    /// 全部阵亡判定:某方是否已无存活单位。
    #[must_use]
    pub fn side_defeated(&self, side: Side) -> bool {
        !self.units.iter().any(|u| u.alive && u.side == side)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn unit(id: i32, side: Side, x: i32, y: i32) -> Unit {
        Unit::new(id, side, UnitKind::Foot, x, y)
    }

    #[test]
    fn belief_updates_only_through_note() {
        let mut s = AgentState::default();
        assert!(s.freshest_belief().is_none());
        s.note(Belief {
            x: 3,
            y: 4,
            seen_at_tick: 10,
            trust: 1.0,
        });
        assert_eq!(s.freshest_belief().unwrap().x, 3);
        // 同位置更新 → 不重复,取更优
        s.note(Belief {
            x: 3,
            y: 4,
            seen_at_tick: 12,
            trust: 0.5,
        });
        assert_eq!(s.beliefs.len(), 1);
        assert_eq!(s.beliefs[0].seen_at_tick, 12);
        assert_eq!(s.beliefs[0].trust, 1.0);
    }

    #[test]
    fn map_bounds_and_occupancy() {
        let mut map = GameMap::new(5, 3);
        assert!(map.walkable(0, 0));
        assert!(!map.walkable(-1, 0));
        assert!(!map.walkable(5, 0));
        map.block(2, 1);
        assert!(!map.walkable(2, 1));

        let g = GameState::new(
            map,
            vec![unit(1, Side::Player, 0, 0), unit(2, Side::Enemy, 1, 1)],
        );
        assert!(g.occupied_by_ally(Side::Player, 0, 0));
        assert!(!g.occupied_by_ally(Side::Player, 1, 1));
        assert_eq!(g.enemy_at(Side::Player, 1, 1).unwrap().id, 2);
        assert!(
            g.enemy_at(Side::Enemy, 1, 1).is_none(),
            "对敌方而言那是自己人"
        );
    }

    #[test]
    fn side_defeated_detects_wipeout() {
        let mut g = GameState::new(
            GameMap::new(4, 4),
            vec![unit(1, Side::Player, 0, 0), unit(2, Side::Enemy, 3, 3)],
        );
        assert!(!g.side_defeated(Side::Player));
        g.units[0].alive = false;
        assert!(g.side_defeated(Side::Player));
    }
}

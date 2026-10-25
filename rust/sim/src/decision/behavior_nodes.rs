//! `BehaviorNodes.cs` 移植 —— 内置 AI 行为节点。
//!
//! 核心思想(RelationDrivenNode):战略层 LLM **写**关系 → 世界史
//! RelationChangedFact;战术层节点 **读**关系 → 直接产动作,零 LLM。
//! 这把"AI 是否聪明"与"AI 是否调用 LLM"完全解耦。
//!
//! 关键不变量:
//!   1. 战术层**绝不**调 LLM —— 本文件所有节点都是纯函数。
//!   2. 节点按 (Priority asc, Id asc) 稳定排序(硬约束 6)。
//!   3. 关系为"中立"时不产动作,让后续节点处理(不强行决策)。
//!   4. 节点不消耗 PRNG,除非显式声明需要。

use std::rc::Rc;

use crate::compat::ordinal_cmp;
use crate::decision::action_submitter::ResolvedAction;
use crate::decision::ai_driver::AiDriver;
use crate::error::SimError;
use crate::events::perception::PerceptionView;

/// 行为节点契约(ADR-0010 D3)。
pub trait BehaviorNode {
    /// 节点 id(同层排序用)。
    fn id(&self) -> &str;

    /// 优先级 —— 数字小者先试。
    fn priority(&self) -> i32;

    /// 尝试触发。`Some` = 已决策;`None` = 本节点不适用,交由后续节点。
    fn try_fire(
        &self,
        view: &PerceptionView,
        agent_id: i32,
        observed_from: &[i32],
    ) -> Option<Vec<ResolvedAction>>;
}

/// 关系驱动节点(ADR-0010 D6)—— 战术层的核心。
///
/// 一句话:**依据"我对眼前这个主体的关系"直接产出动作,零 LLM。**
///
/// ```text
/// 眼前的事:A 看见 B 攻击了 A 的盟友
///   ↓
/// A 查 (A, B) 关系 = hostile
///   ↓
/// 本节点命中 → 输出 "攻击 B"
/// ```
pub struct RelationDrivenNode {
    hostile_action: String,
    allied_action: String,
    trade_action: String,
}

impl Default for RelationDrivenNode {
    fn default() -> Self {
        RelationDrivenNode {
            hostile_action: "declare_war".into(),
            allied_action: "send_aid".into(),
            trade_action: "open_trade".into(),
        }
    }
}

impl RelationDrivenNode {
    pub fn new(hostile_action: &str, allied_action: &str, trade_action: &str) -> Self {
        RelationDrivenNode {
            hostile_action: hostile_action.into(),
            allied_action: allied_action.into(),
            trade_action: trade_action.into(),
        }
    }

    fn make_reply(from: i32, to: i32, schema: &str) -> ResolvedAction {
        ResolvedAction {
            agent_id: from,
            schema: schema.to_string(),
            payload: Some(format!(r#"{{"target":{to}}}"#)),
            ..ResolvedAction::default()
        }
    }
}

impl BehaviorNode for RelationDrivenNode {
    fn id(&self) -> &str {
        "relation_driven"
    }

    fn priority(&self) -> i32 {
        100
    }

    fn try_fire(
        &self,
        view: &PerceptionView,
        agent_id: i32,
        observed_from: &[i32],
    ) -> Option<Vec<ResolvedAction>> {
        let world = view.world.as_ref()?; // 无世界投影 → 不适用
        if observed_from.is_empty() {
            return None;
        }

        // 取最近一个能查到关系的主体
        for &other in observed_from.iter().rev() {
            if other == agent_id {
                continue; // 自己的信,跳过
            }
            let Some(rel) = world.relation(agent_id, other) else {
                continue; // 没记录关系 → 让其他节点
            };

            match rel.kind.as_str() {
                "hostile" => {
                    return Some(vec![Self::make_reply(
                        agent_id,
                        other,
                        &self.hostile_action,
                    )])
                }
                "allied" => {
                    return Some(vec![Self::make_reply(agent_id, other, &self.allied_action)])
                }
                "trade" => {
                    return Some(vec![Self::make_reply(agent_id, other, &self.trade_action)])
                }
                // 中立 / 未知 → 不产动作,让后续节点处理
                _ => continue,
            }
        }

        None
    }
}

/// 自身濒危节点 —— 调用方标记 "in_danger" 时撤退。
pub struct ReactiveDefendNode {
    self_agent_id: i32,
}

impl ReactiveDefendNode {
    pub fn new(self_agent_id: i32) -> Self {
        ReactiveDefendNode { self_agent_id }
    }
}

impl BehaviorNode for ReactiveDefendNode {
    fn id(&self) -> &str {
        "reactive_defend"
    }

    /// 最高优先 —— 活着最重要。
    fn priority(&self) -> i32 {
        10
    }

    fn try_fire(
        &self,
        view: &PerceptionView,
        agent_id: i32,
        _observed_from: &[i32],
    ) -> Option<Vec<ResolvedAction>> {
        if agent_id != self.self_agent_id {
            return None;
        }
        let world = view.world.as_ref()?;

        // 引擎不解释 HP 数值(硬约束:引擎不解析载荷)。
        // 调用方把"濒危"判定结果写进 AgentField("in_danger"),本节点只读这个标记。
        let in_danger = world.agent_field(agent_id, "in_danger")?;
        if in_danger.size_bytes == 0 {
            return None;
        }

        Some(vec![ResolvedAction {
            agent_id,
            schema: "retreat".into(),
            payload: Some(r#"{"reason":"in_danger"}"#.into()),
            ..ResolvedAction::default()
        }])
    }
}

/// 威胁响应节点 —— 收到攻击类事件就反击。
pub struct ThreatResponseNode;

impl BehaviorNode for ThreatResponseNode {
    fn id(&self) -> &str {
        "threat_response"
    }

    fn priority(&self) -> i32 {
        50
    }

    fn try_fire(
        &self,
        _view: &PerceptionView,
        agent_id: i32,
        observed_from: &[i32],
    ) -> Option<Vec<ResolvedAction>> {
        if observed_from.is_empty() {
            return None;
        }

        // 无条件反击"最近一个发来消息的主体" —— 具体是否攻击由 ImpactResolver 判
        let last = observed_from[observed_from.len() - 1];
        if last == agent_id {
            return None;
        }

        Some(vec![ResolvedAction {
            agent_id,
            schema: "counter_attack".into(),
            payload: Some(format!(r#"{{"target":{last}}}"#)),
            ..ResolvedAction::default()
        }])
    }
}

/// 闲置节点 —— 兜底,永远触发,产出 NoOp。
pub struct IdleNode;

impl BehaviorNode for IdleNode {
    fn id(&self) -> &str {
        "idle"
    }

    /// 最后(i32::MAX)。
    fn priority(&self) -> i32 {
        i32::MAX
    }

    fn try_fire(
        &self,
        _view: &PerceptionView,
        agent_id: i32,
        _observed_from: &[i32],
    ) -> Option<Vec<ResolvedAction>> {
        Some(vec![ResolvedAction {
            agent_id,
            schema: "no_op".into(),
            payload: Some("{}".into()),
            ..ResolvedAction::default()
        }])
    }
}

/// 内置 AI 驱动(ADR-0010 D4)—— 战术层默认实现,**零 LLM**。
///
/// 节点按 `(Priority asc, Id asc)` 稳定排序后依次尝试;第一个触发的节点
/// 胜出。全部不适用时报错(不静默产出 NoOp)—— 除非调用方显式包含
/// [`IdleNode`]。
pub struct BuiltinAiDriver {
    owning_agent_id: i32,
    /// 稳定排序:Priority asc, Id asc(硬约束 6)
    nodes: Vec<Rc<dyn BehaviorNode>>,
}

impl BuiltinAiDriver {
    /// # Errors
    /// 节点列表为空(`SimError::Configuration`)。
    pub fn new(owning_agent_id: i32, nodes: Vec<Rc<dyn BehaviorNode>>) -> Result<Self, SimError> {
        if nodes.is_empty() {
            return Err(SimError::Configuration(format!(
                "BuiltinAiDriver for agent {owning_agent_id} requires at least one behavior node"
            )));
        }

        let mut nodes = nodes;
        nodes.sort_by(|a, b| {
            a.priority()
                .cmp(&b.priority())
                .then_with(|| ordinal_cmp(a.id(), b.id()))
        });

        Ok(BuiltinAiDriver {
            owning_agent_id,
            nodes,
        })
    }

    #[must_use]
    pub fn node_count(&self) -> usize {
        self.nodes.len()
    }
}

impl AiDriver for BuiltinAiDriver {
    fn owning_agent_id(&self) -> i32 {
        self.owning_agent_id
    }

    fn decide(&mut self, view: &PerceptionView) -> Result<Vec<ResolvedAction>, SimError> {
        let observed = view.observed_from.clone().unwrap_or_default();
        for node in &self.nodes {
            if let Some(actions) = node.try_fire(view, self.owning_agent_id, &observed) {
                return Ok(actions);
            }
        }

        Err(SimError::Configuration(format!(
            "No behavior node fired for agent {} (viewHash=0x{:016X}). Add an IdleNode for fallback.",
            self.owning_agent_id, view.view_hash
        )))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::world::sim_world::{Relation, WorldView};
    use std::collections::BTreeMap;

    fn view_with_relation(a: i32, b: i32, kind: &str) -> PerceptionView {
        let mut relations = BTreeMap::new();
        relations.insert(
            crate::world::relation_key::RelationKey::new(a, b),
            Relation::new(kind),
        );
        let world = Rc::new(WorldView::new(0, relations, BTreeMap::new()));
        PerceptionView::new(a, 0, 0x1234, 1)
            .with_world(world)
            .with_observed_from(vec![b])
    }

    #[test]
    fn relation_driven_fires_by_kind() {
        // hostile → declare_war
        let v = view_with_relation(1, 2, "hostile");
        let node = RelationDrivenNode::default();
        let actions = node.try_fire(&v, 1, &[2]).unwrap();
        assert_eq!(actions[0].schema, "declare_war");
        assert_eq!(actions[0].payload.as_deref(), Some(r#"{"target":2}"#));

        // allied → send_aid
        let v = view_with_relation(1, 2, "allied");
        assert_eq!(node.try_fire(&v, 1, &[2]).unwrap()[0].schema, "send_aid");

        // neutral → 不产动作(让后续节点处理)
        let v = view_with_relation(1, 2, "neutral");
        assert!(node.try_fire(&v, 1, &[2]).is_none());
    }

    #[test]
    fn builtin_driver_sorts_by_priority_then_id() {
        // ThreatResponse(50) 应排在 RelationDriven(100) 前;Idle(i32::MAX) 最后
        let driver = BuiltinAiDriver::new(
            1,
            vec![
                Rc::new(RelationDrivenNode::default()),
                Rc::new(IdleNode),
                Rc::new(ThreatResponseNode),
            ],
        )
        .unwrap();
        assert_eq!(driver.node_count(), 3);

        // IdleNode 兜底:无关系时威胁响应先命中(observed 非空)
        let v = view_with_relation(1, 2, "neutral");
        let mut driver = driver;
        let actions = AiDriver::decide(&mut driver, &v);
        // ThreatResponse 无条件反击最近发件人(2 != 1)
        assert_eq!(actions.unwrap()[0].schema, "counter_attack");
    }

    #[test]
    fn builtin_driver_requires_nodes_and_errors_without_idle() {
        assert!(BuiltinAiDriver::new(1, vec![]).is_err());

        // 只有 RelationDriven、observed 为空 → 全不适用 → 报错(不静默 NoOp)
        let mut driver =
            BuiltinAiDriver::new(1, vec![Rc::new(RelationDrivenNode::default())]).unwrap();
        let v = PerceptionView::new(1, 0, 0x1234, 0);
        assert!(AiDriver::decide(&mut driver, &v).is_err());
    }
}

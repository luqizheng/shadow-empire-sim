//! `PathCondition.cs` 移植 —— 存量路径式条件的兼容适配器。
//!
//! 定位:**唯一**认识路径字符串语法的数据类。
//!   * 条件语义层(Condition trait)不认识路径
//!   * 查询层(WorldContext)不认识路径
//!   * 只有 PathResolver + PathCondition 认识
//!
//! 反设计警告(C# 原文,移植保持):
//!   新写的条件**不必**用 PathCondition。需要新语义时,直接实现
//!   `Condition` 并在 WorldContext 上加一个查询方法即可。

use std::any::Any;
use std::rc::Rc;

use crate::compat::format_g6;
use crate::core::conditions::{Condition, ConditionStatus, ConditionVerdict};
use crate::world::world_context::WorldContext;
use crate::world::world_state::entity_field;

/// 条件算子(ADR-0008 D6 · 引擎机制层)。C# 定义于 EventSkeleton.cs。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum ConditionOp {
    #[default]
    Gte,
    Lte,
    Eq,
    Neq,
    In,
    NotIn,
}

/// 路径式条件(原 Condition 数据类 · 接口化改造)。
///
/// 世界状态路径语法:
///   * `"tick"`
///   * `"entities.<entityId>.<fieldName>"`
///   * `"entities.<entityId>.exists"` / `"entities.<entityId>.alive"`
///
/// 具体势力名与人物 id 由游戏层提供,引擎不内置任何具体标识符。
#[derive(Debug, Clone, Default)]
pub struct PathCondition {
    /// 条件 id(供 evidence 引用)。
    pub id: Option<String>,
    /// 世界状态路径(见类型级文档)。
    pub subject_path: Option<String>,
    pub op: ConditionOp,
    /// 比较值(数组以支持 In / NotIn)。
    pub operand: Vec<f64>,
    /// 人类可读说明(供 UI 展示,不参与计算)。
    pub note: Option<String>,
}

impl PathCondition {
    pub fn new(id: &str, subject_path: &str, op: ConditionOp, operand: &[f64]) -> Self {
        PathCondition {
            id: Some(id.to_string()),
            subject_path: Some(subject_path.to_string()),
            op,
            operand: operand.to_vec(),
            note: None,
        }
    }

    fn describe_operand(&self) -> String {
        self.operand
            .iter()
            .map(|v| format_g6(*v))
            .collect::<Vec<_>>()
            .join(", ")
    }

    fn describe_operand_with_op(&self) -> String {
        format!(
            "{} {}",
            PathResolver::op_symbol(self.op),
            self.describe_operand()
        )
    }
}

impl Condition for PathCondition {
    fn id(&self) -> Option<&str> {
        self.id.as_deref()
    }

    /// 人类可读描述。优先用 Note(策划写的说明更贴近语义),
    /// 否则回退到"路径 + 算子 + 操作数"的机械描述。
    fn describe(&self) -> String {
        if let Some(note) = self.note.as_deref() {
            if !note.is_empty() {
                return note.to_string();
            }
        }
        format!(
            "{} {} {}",
            self.subject_path.as_deref().unwrap_or("<null>"),
            PathResolver::op_symbol(self.op),
            self.describe_operand()
        )
    }

    /// 求值。语法/路径无法解析 → false(与重构前行为一致)。
    /// 需要区分"读不到"与"不满足"的调用方,用 `evaluate_detail`。
    fn is_match(&self, ctx: &dyn WorldContext) -> bool {
        self.evaluate_detail(ctx)
            .is_some_and(|v| v.status == ConditionStatus::Match)
    }

    /// 带三态的求值。Unknown = 路径不可解析(势力不存在 / 字段名未知 /
    /// 实体未登记),上层据此判定结构性破坏。
    fn evaluate_detail(&self, ctx: &dyn WorldContext) -> Option<ConditionVerdict> {
        let Some(actual) = PathResolver::try_resolve(self.subject_path.as_deref(), ctx) else {
            return Some(ConditionVerdict::unknown(format!(
                "<无法读取: {}>",
                self.subject_path.as_deref().unwrap_or("<null>")
            )));
        };

        if PathResolver::compare(actual, self.op, &self.operand) {
            return Some(ConditionVerdict::matched());
        }

        Some(ConditionVerdict::mismatch(
            format_g6(actual),
            self.describe_operand_with_op(),
        ))
    }

    fn as_any(&self) -> &dyn Any {
        self
    }

    fn clone_condition(&self) -> Rc<dyn Condition> {
        // 全部字段为持有值,derive(Clone) 即深拷贝
        Rc::new(self.clone())
    }
}

/// 路径解析器(2026-09-21 新增)。
///
/// **全代码库唯一**认识 "entities.x.y" 这种路径语法的地方。
/// 职责 = 把路径字符串翻译成 WorldContext 的强类型查询调用。
pub struct PathResolver;

impl PathResolver {
    /// 解析路径并读取数值。`None` = 路径不可解析(势力/实体/字段不存在)。
    #[must_use]
    pub fn try_resolve(subject_path: Option<&str>, ctx: &dyn WorldContext) -> Option<f64> {
        let path = subject_path?;
        if path.is_empty() {
            return None;
        }

        let parts: Vec<&str> = path.split('.').collect();

        // 单段:全局量
        if parts.len() == 1 {
            if parts[0] == "tick" {
                return Some(f64::from(ctx.tick()));
            }
            return None;
        }

        // entities.<entityId>.exists / .alive —— 伪字段,**必须先判**
        //
        // 变更留痕(C# 原文):此前本块与实体字段块守卫完全相同,实体字段块
        // 先行 return,伪字段块恒不执行 → 文档化的伪字段语法静默失效。
        // 修法:伪字段判定提到实体字段判定之前(而不是改守卫条件)。
        if parts.len() == 3 && parts[0] == "entities" {
            if parts[2] == entity_field::EXISTS {
                return Some(if ctx.exists(Some(parts[1])) { 1.0 } else { 0.0 });
            }
            if parts[2] == entity_field::ALIVE {
                return Some(if ctx.is_alive(Some(parts[1])) {
                    1.0
                } else {
                    0.0
                });
            }
            // entities.<entityId>.<field>
            return ctx.try_get_entity_value(Some(parts[1]), parts[2]);
        }

        None
    }

    /// 数值比较(原 ConditionEvaluator.Compare · 2026-09-21 迁入)。
    ///
    /// 反设计警告:**不要往这里加新算子**来表达新语义。
    #[must_use]
    pub fn compare(actual: f64, op: ConditionOp, operand: &[f64]) -> bool {
        match op {
            ConditionOp::Gte => !operand.is_empty() && actual >= operand[0],
            ConditionOp::Lte => !operand.is_empty() && actual <= operand[0],
            ConditionOp::Eq => !operand.is_empty() && (actual - operand[0]).abs() < 1e-9,
            ConditionOp::Neq => !operand.is_empty() && (actual - operand[0]).abs() >= 1e-9,
            ConditionOp::In => operand.iter().any(|o| (actual - o).abs() < 1e-9),
            ConditionOp::NotIn => !operand.iter().any(|o| (actual - o).abs() < 1e-9),
        }
    }

    /// 算子符号(供证据链人类可读输出)。
    #[must_use]
    pub fn op_symbol(op: ConditionOp) -> &'static str {
        match op {
            ConditionOp::Gte => ">=",
            ConditionOp::Lte => "<=",
            ConditionOp::Eq => "==",
            ConditionOp::Neq => "!=",
            ConditionOp::In => "IN",
            ConditionOp::NotIn => "NOT IN",
        }
    }
}

/// 深拷贝(C# `PathCondition.CloneCondition` 静态分派)。供 ConditionSet
/// 统一调用;全部实现都走 [`Condition::clone_condition`] 协议。
#[must_use]
pub fn clone_condition(c: &Rc<dyn Condition>) -> Rc<dyn Condition> {
    c.clone_condition()
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::cell::RefCell;
    use std::rc::Rc;

    use crate::error::Shared;
    use crate::world::world_state::WorldState;
    use crate::world::world_state_reader::{EntityRegistryFace, WorldStateReader};

    struct TestWorld {
        tick: i32,
        alpha: f64,
    }
    impl WorldState for TestWorld {
        fn seed(&self) -> i32 {
            7
        }
        fn current_tick(&self) -> i32 {
            self.tick
        }
        fn set_current_tick(&mut self, t: i32) {
            self.tick = t;
        }
        fn get_entity(&self, entity_id: &str) -> Option<&dyn Any> {
            if entity_id == "e0" {
                Some(&self.alpha)
            } else {
                None
            }
        }
        fn try_read_field(&self, entity_id: &str, field: &str) -> Option<f64> {
            if entity_id == "e0" && field == "alpha" {
                Some(self.alpha)
            } else {
                None
            }
        }
    }

    fn reader() -> WorldStateReader {
        WorldStateReader::new(Rc::new(RefCell::new(TestWorld {
            tick: 100,
            alpha: 50.0,
        })) as Shared<dyn WorldState>)
    }

    // 移植自 FieldKeyTests.PathCondition_WithBinder_EvaluatesThroughStronglyTypedPath 的路径语义
    #[test]
    fn path_condition_hit_and_miss() {
        let r = reader();
        let hit = PathCondition::new("c", "entities.e0.alpha", ConditionOp::Gte, &[50.0]);
        let v = hit.evaluate_detail(&r).unwrap();
        assert_eq!(v.status, ConditionStatus::Match);
        assert!(hit.is_match(&r));

        let miss = PathCondition::new("c", "entities.e0.alpha", ConditionOp::Gte, &[51.0]);
        assert_eq!(
            miss.evaluate_detail(&r).unwrap().status,
            ConditionStatus::Mismatch
        );
    }

    #[test]
    fn path_condition_unknown_entity_reports_unknown() {
        let r = reader();
        let c = PathCondition::new("c", "entities.missing.alpha", ConditionOp::Gte, &[1.0]);
        assert_eq!(
            c.evaluate_detail(&r).unwrap().status,
            ConditionStatus::Unknown
        );
        assert!(!c.is_match(&r));
    }

    #[test]
    fn tick_and_compare_operators() {
        let r = reader();
        let t = PathCondition::new("c", "tick", ConditionOp::Lte, &[100.0]);
        assert!(t.is_match(&r));
        let t2 = PathCondition::new("c", "tick", ConditionOp::Lte, &[99.0]);
        assert!(!t2.is_match(&r));

        // 空操作数:Gte/Lte/Eq/Neq false;NotIn true(与 C# 一致)
        assert!(!PathResolver::compare(5.0, ConditionOp::Gte, &[]));
        assert!(PathResolver::compare(5.0, ConditionOp::NotIn, &[]));
        assert!(PathResolver::compare(5.0, ConditionOp::In, &[5.0 + 1e-10]));
        assert!(!PathResolver::compare(5.0, ConditionOp::NotIn, &[5.0]));
        // Eq 容差 1e-9
        assert!(PathResolver::compare(1.0, ConditionOp::Eq, &[1.0 + 5e-10]));
    }

    #[test]
    fn pseudo_fields_need_registry() {
        let mut r = reader();
        let concrete = Rc::new(RefCell::new(
            crate::world::world_state_reader::InMemoryEntityRegistry::new(),
        ));
        concrete.borrow_mut().register(Some("e0"));
        let registry: Rc<RefCell<dyn EntityRegistryFace>> = concrete;
        r.set_entity_registry(Rc::clone(&registry));

        let exists = PathCondition::new("c", "entities.e0.exists", ConditionOp::Gte, &[1.0]);
        assert_eq!(
            exists.evaluate_detail(&r).unwrap().status,
            ConditionStatus::Match
        );

        let alive = PathCondition::new("c", "entities.e0.alive", ConditionOp::Gte, &[1.0]);
        assert_eq!(
            alive.evaluate_detail(&r).unwrap().status,
            ConditionStatus::Match
        );

        registry.borrow_mut().mark_dead(Some("e0"));
        let exists2 = PathCondition::new("c", "entities.e0.exists", ConditionOp::Gte, &[1.0]);
        assert!(exists2.is_match(&r), "死了但仍在册: exists=1");
        let alive2 = PathCondition::new("c", "entities.e0.alive", ConditionOp::Gte, &[1.0]);
        assert!(!alive2.is_match(&r), "死了: alive=0");
    }
}

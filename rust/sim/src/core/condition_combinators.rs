//! `ConditionCombinators.cs` 移植 —— 条件组合器(替代 BoolExprParser)。
//!
//! 为什么废弃字符串表达式解析器(C# 用户裁定):
//!   * 只能表达 AND / OR / NOT,表达不了"至少 2 个满足"——加需求就得改语法
//!   * 报错信息差("位置 17 处语法错误")
//!   * 组合器是纯代码对象:可嵌套、可单测、IDE 可跳转、编译期可查错
//!
//! Rust 映射:AllOf / AnyOf / Not 三个 C# 类共享抽象基类 `CompositeCondition`
//! —— 按"类继承 → enum 分发"的移植规约折叠为一个结构体 + [`CompositeKind`]。

use std::any::Any;
use std::rc::Rc;

use crate::core::conditions::{Condition, ConditionHandle, ConditionStatus, ConditionVerdict};
use crate::world::world_context::WorldContext;

/// 组合器种类(C# 三个子类的枚举化)。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CompositeKind {
    /// 全部满足(AND)。短路:遇 Mismatch 停。语义等价于原 ConditionMode.All。
    AllOf,
    /// 任一满足(OR)。短路:遇 Match 停。语义等价于原 ConditionMode.Any。
    AnyOf,
    /// 取反(NOT)。持有一个子条件。
    Not,
}

/// 组合器:持有一组子条件,提供统一的 Describe 与克隆。
#[derive(Clone)]
pub struct CompositeCondition {
    pub id: Option<String>,
    pub kind: CompositeKind,
    /// 子条件列表(求值顺序 = 数组序,不得重排)。
    pub children: Vec<ConditionHandle>,
}

impl CompositeCondition {
    /// 全部满足(AND)。C# `new AllOf(id, children...)`。
    pub fn all_of(id: Option<&str>, children: Vec<ConditionHandle>) -> Rc<dyn Condition> {
        Rc::new(CompositeCondition {
            id: id.map(str::to_string),
            kind: CompositeKind::AllOf,
            children,
        })
    }

    /// 任一满足(OR)。C# `new AnyOf(id, children...)`。
    pub fn any_of(id: Option<&str>, children: Vec<ConditionHandle>) -> Rc<dyn Condition> {
        Rc::new(CompositeCondition {
            id: id.map(str::to_string),
            kind: CompositeKind::AnyOf,
            children,
        })
    }

    /// 取反(NOT)。C# `new Not(id, child)`。
    pub fn not(id: Option<&str>, child: ConditionHandle) -> Rc<dyn Condition> {
        Rc::new(CompositeCondition {
            id: id.map(str::to_string),
            kind: CompositeKind::Not,
            children: vec![child],
        })
    }

    fn operator_name(&self) -> &'static str {
        match self.kind {
            CompositeKind::AllOf => "AND",
            CompositeKind::AnyOf => "OR",
            CompositeKind::Not => "NOT",
        }
    }

    fn describe(&self) -> String {
        if self.kind == CompositeKind::Not {
            let c = self.children.first();
            return format!(
                "NOT {}",
                c.map_or_else(|| "<null>".to_string(), |c| c.describe())
            );
        }
        let mut sb = String::from("(");
        for (i, child) in self.children.iter().enumerate() {
            if i > 0 {
                sb.push(' ');
                sb.push_str(self.operator_name());
                sb.push(' ');
            }
            sb.push_str(&child.describe());
        }
        sb.push(')');
        sb
    }

    /// 三态汇总:任一子条件返回 Unknown 且其余均未决定性满足 →
    /// 整体 Unknown(结构性破坏向上传播)。
    ///
    /// 规则(保守):
    ///   * AllOf —— 任一 Unknown 且无 Mismatch → Unknown;有 Mismatch → Mismatch
    ///   * AnyOf —— 任一 Match → Match;全 Mismatch → Mismatch;否则 → Unknown
    fn combine_verdict(&self, aggregate: ConditionStatus, saw_unknown: bool) -> ConditionVerdict {
        if !saw_unknown {
            return ConditionVerdict {
                status: aggregate,
                actual: None,
                expected: None,
            };
        }
        ConditionVerdict::unknown("<子条件无法判定>")
    }

    fn evaluate_detail(&self, ctx: &dyn WorldContext) -> ConditionVerdict {
        match self.kind {
            CompositeKind::AllOf => {
                let mut saw_unknown = false;
                for child in &self.children {
                    let v = evaluate_child(child, ctx);
                    if v.status == ConditionStatus::Mismatch {
                        return v; // 短路
                    }
                    if v.status == ConditionStatus::Unknown {
                        saw_unknown = true;
                    }
                }
                self.combine_verdict(ConditionStatus::Match, saw_unknown)
            }
            CompositeKind::AnyOf => {
                let mut saw_unknown = false;
                for child in &self.children {
                    let v = evaluate_child(child, ctx);
                    if v.status == ConditionStatus::Match {
                        return v; // 短路
                    }
                    if v.status == ConditionStatus::Unknown {
                        saw_unknown = true;
                    }
                }
                if saw_unknown {
                    return ConditionVerdict::unknown("<任一子条件无法判定>");
                }
                ConditionVerdict::mismatch("<全部子条件均不满足>", self.describe())
            }
            CompositeKind::Not => {
                if self.children.is_empty() {
                    return ConditionVerdict::unknown("<NOT 无子条件>");
                }
                match evaluate_child(&self.children[0], ctx).status {
                    ConditionStatus::Match => ConditionVerdict::mismatch("满足", "不满足"),
                    ConditionStatus::Mismatch => ConditionVerdict::matched(),
                    // 子条件 Unknown → 取反仍 Unknown(不得把"不知道"变成"知道")
                    ConditionStatus::Unknown => {
                        ConditionVerdict::unknown("<子条件无法判定，取反亦无法判定>")
                    }
                }
            }
        }
    }

    fn clone_condition(&self) -> ConditionHandle {
        // 深拷贝子条件(统一走 clone_condition 分派)
        Rc::new(CompositeCondition {
            id: self.id.clone(),
            kind: self.kind,
            children: self.children.iter().map(|c| c.clone_condition()).collect(),
        })
    }
}

/// 单个子条件的三态求值。只有 bool 的实现:Unknown 无从表达,
/// 按 Match/Mismatch 处理(C# `AllOf.EvaluateChild` 同语义)。
pub fn evaluate_child(child: &ConditionHandle, ctx: &dyn WorldContext) -> ConditionVerdict {
    if let Some(v) = child.evaluate_detail(ctx) {
        return v;
    }
    if child.is_match(ctx) {
        ConditionVerdict::matched()
    } else {
        ConditionVerdict::mismatch("<不可判定细节>", child.describe())
    }
}

impl Condition for CompositeCondition {
    fn id(&self) -> Option<&str> {
        self.id.as_deref()
    }

    fn describe(&self) -> String {
        CompositeCondition::describe(self)
    }

    fn is_match(&self, ctx: &dyn WorldContext) -> bool {
        self.evaluate_detail(ctx).status == ConditionStatus::Match
    }

    fn evaluate_detail(&self, ctx: &dyn WorldContext) -> Option<ConditionVerdict> {
        Some(CompositeCondition::evaluate_detail(self, ctx))
    }

    fn as_any(&self) -> &dyn Any {
        self
    }

    fn clone_condition(&self) -> ConditionHandle {
        CompositeCondition::clone_condition(self)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::core::path_condition::{ConditionOp, PathCondition};

    /// 恒真 / 恒假条件(只实现 is_match 的路径)。
    struct Always(bool);
    impl Condition for Always {
        fn id(&self) -> Option<&str> {
            None
        }
        fn describe(&self) -> String {
            if self.0 {
                "always".into()
            } else {
                "never".into()
            }
        }
        fn is_match(&self, _ctx: &dyn WorldContext) -> bool {
            self.0
        }
        fn as_any(&self) -> &dyn Any {
            self
        }
        fn clone_condition(&self) -> ConditionHandle {
            Rc::new(Always(self.0))
        }
    }

    struct NullCtx;
    impl WorldContext for NullCtx {
        fn tick(&self) -> i32 {
            0
        }
        fn exists(&self, _: Option<&str>) -> bool {
            false
        }
        fn is_alive(&self, _: Option<&str>) -> bool {
            false
        }
        fn is_dissolved(&self, _: Option<&str>) -> bool {
            false
        }
        fn entity_exists(&self, _: Option<&str>) -> bool {
            false
        }
        fn try_get_entity_value(&self, _: Option<&str>, _: &str) -> Option<f64> {
            None
        }
    }

    fn c(v: bool) -> ConditionHandle {
        Rc::new(Always(v))
    }

    fn p(id: &str, path: &str) -> ConditionHandle {
        Rc::new(PathCondition::new(id, path, ConditionOp::Gte, &[1.0]))
    }

    #[test]
    fn all_of_short_circuits_and_propagates_unknown() {
        let ctx = NullCtx;
        let all = CompositeCondition::all_of(None, vec![c(true), c(false), c(true)]);
        assert!(!all.is_match(&ctx));

        // Unknown 传播:全部未知 → 整体 Unknown
        let unknown = CompositeCondition::all_of(
            None,
            vec![p("a", "entities.x.missing"), p("b", "entities.x.missing2")],
        );
        assert_eq!(
            unknown.evaluate_detail(&ctx).unwrap().status,
            ConditionStatus::Unknown
        );

        // Mismatch 压过 Unknown(已确定失败)
        let mixed = CompositeCondition::all_of(
            None,
            vec![p("a", "entities.x.missing"), p("b", "tick")], // tick=0 < 1 → Mismatch
        );
        assert_eq!(
            mixed.evaluate_detail(&ctx).unwrap().status,
            ConditionStatus::Mismatch
        );
    }

    #[test]
    fn any_of_and_not() {
        let ctx = NullCtx;
        let any = CompositeCondition::any_of(None, vec![c(false), c(true)]);
        assert!(any.is_match(&ctx));

        let any_all_bad = CompositeCondition::any_of(None, vec![c(false), c(false)]);
        assert!(!any_all_bad.is_match(&ctx));

        let not = CompositeCondition::not(None, c(false));
        assert!(not.is_match(&ctx));
        let not2 = CompositeCondition::not(None, c(true));
        assert!(!not2.is_match(&ctx));

        // Unknown 取反仍 Unknown(不得把"不知道"变成"知道")
        let not_unknown = CompositeCondition::not(None, p("a", "entities.x.missing"));
        assert_eq!(
            not_unknown.evaluate_detail(&ctx).unwrap().status,
            ConditionStatus::Unknown
        );
    }

    #[test]
    fn describe_nested() {
        let ctx = NullCtx;
        let inner = CompositeCondition::any_of(None, vec![c(true), c(false)]);
        let outer = CompositeCondition::all_of(None, vec![inner, c(true)]);
        assert_eq!(outer.describe(), "((always OR never) AND always)");
        assert_eq!(outer.id(), None);
        assert!(outer.is_match(&ctx));
    }
}

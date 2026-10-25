//! `ConditionEvaluator.cs` 移植 —— 条件求值器(ADR-0008 D6 · 接口化重构)。
//!
//! 求值纪律(硬约束,不得因移植放松):
//!   1. 纯函数:无副作用
//!   2. 不消耗 PRNG(确定性 · ADR-0001)
//!   3. 短路求值:All 遇 false 停 / Any 遇 true 停
//!   4. 求值顺序 = conditions 数组序
//!   5. 公理 2:求值不得引入玩家未探知的信息(实现方负责)

use std::rc::Rc;

use crate::compat::format_g6;
use crate::core::conditions::{Condition, ConditionHandle, ConditionStatus};
use crate::events::skeleton::{ConditionEvidence, ConditionMode, ConditionSet};
use crate::world::world_context::WorldContext;

/// 条件求值结果(ADR-0008 D6)。含证据链,供因果链 UI 与 bug 复现。
#[derive(Debug, Clone, Default)]
pub struct ConditionResult {
    /// 整体是否通过。
    pub passed: bool,
    /// 结构性破坏(目标不存在等)→ 上层应判 Cancelled 而非 Waiting。
    pub structurally_broken: bool,
    /// 导致失败/破坏的条件 id。
    pub failed_condition_id: Option<String>,
    /// 失败时的实际值(人类可读)。
    pub actual_value: Option<String>,
    /// 失败条件的期望值(人类可读)。
    pub expected_value: Option<String>,
    /// 逐条条件的结果(供 UI 展开)。
    pub traces: Vec<ConditionTrace>,
}

impl ConditionResult {
    /// 提取证据链条目(失败条件)。
    #[must_use]
    pub fn to_evidence(&self) -> ConditionEvidence {
        ConditionEvidence {
            condition_id: self.failed_condition_id.clone(),
            expected: self.expected_value.clone(),
            actual: self.actual_value.clone(),
            note: None,
        }
    }
}

/// 单条条件的求值轨迹(2026-09-21 接口化改造)。
///
/// 变更留痕(C# 原文):原 SubjectPath 字段改为 Description ——
/// 接口化后条件可以没有路径;改为存 `describe()` 的输出,语义更普适。
#[derive(Debug, Clone)]
pub struct ConditionTrace {
    pub condition_id: Option<String>,
    /// 条件的人类可读描述(`describe()` 的输出)。
    pub description: String,
    /// 是否可判定(false = Unknown / 结构性破坏)。
    pub resolved: bool,
    /// 数值型实际值。非数值条件(如纯布尔组合器)保持 NaN ——
    /// 这类条件的证据走 `actual_text` 字段。
    pub actual: f64,
    /// 实际值的人类可读形式(非数值条件用)。
    pub actual_text: Option<String>,
    pub passed: bool,
    pub note: Option<String>,
}

/// 条件求值器(ADR-0008 D6)。
pub struct ConditionEvaluator {
    ctx: Rc<dyn WorldContext>,
}

impl ConditionEvaluator {
    pub fn new(ctx: Rc<dyn WorldContext>) -> Self {
        ConditionEvaluator { ctx }
    }

    /// 当前查询上下文(供上层复用,只读语义)。
    #[must_use]
    pub fn context(&self) -> &dyn WorldContext {
        &*self.ctx
    }

    /// 求值条件集。纯函数,可重复调用得到相同结果(同一世界状态下)。
    ///
    /// C# 留痕:投票/玩家确认的特殊条件检查(VoteReq / PlayerReq)已删除;
    /// 仅求值 `ConditionSet.conditions`。
    #[must_use]
    pub fn evaluate(&self, set: Option<&ConditionSet>) -> ConditionResult {
        let result = ConditionResult {
            passed: true,
            ..ConditionResult::default()
        };

        let Some(set) = set else { return result };
        if set.conditions.is_empty() {
            return result;
        }

        match set.mode {
            ConditionMode::Any => self.evaluate_any(&set.conditions, result),
            ConditionMode::Custom => self.evaluate_custom(&set.conditions, result),
            ConditionMode::All => self.evaluate_all(&set.conditions, result),
        }
    }

    fn evaluate_all(
        &self,
        conditions: &[ConditionHandle],
        mut result: ConditionResult,
    ) -> ConditionResult {
        // 短路:遇 false 停
        for c in conditions {
            let trace = self.evaluate_single(c);
            result.traces.push(trace.clone());

            if !trace.resolved {
                // 无法判定 = 结构性破坏(如目标 NPC 已不存在 / 情报未探知)
                result.passed = false;
                result.structurally_broken = true;
                result.failed_condition_id = c.id().map(str::to_string);
                result.actual_value =
                    Some(trace.actual_text.unwrap_or_else(|| "<无法判定>".into()));
                result.expected_value = Some(trace.description.clone());
                return result;
            }

            if !trace.passed {
                result.passed = false;
                result.failed_condition_id = c.id().map(str::to_string);
                result.actual_value = Some(format_actual(&trace));
                result.expected_value = Some(trace.description.clone());
                return result;
            }
        }
        result.passed = true;
        result
    }

    fn evaluate_any(
        &self,
        conditions: &[ConditionHandle],
        mut result: ConditionResult,
    ) -> ConditionResult {
        // 短路:遇 true 停
        let mut any_resolved = false;

        for (i, c) in conditions.iter().enumerate() {
            let trace = self.evaluate_single(c);
            let resolved = trace.resolved;
            let passed = trace.passed;
            result.traces.push(trace);

            if resolved {
                any_resolved = true;
                if passed {
                    result.passed = true;
                    return result;
                }
            }
            let _ = i;
        }

        result.passed = false;
        if !any_resolved {
            result.structurally_broken = true;
            result.failed_condition_id =
                conditions.first().and_then(|c| c.id()).map(str::to_string);
            result.actual_value = Some("<全部条件无法判定>".into());
            result.expected_value = Some("任一满足".into());
            return result;
        }

        // 记录第一条失败条件作为证据
        for (i, trace) in result.traces.iter().enumerate() {
            if trace.resolved && !trace.passed {
                result.failed_condition_id = conditions[i].id().map(str::to_string);
                result.actual_value = Some(format_actual(trace));
                result.expected_value = Some(trace.description.clone());
                break;
            }
        }
        result
    }

    /// 自定义模式(2026-09-21 重构)。
    ///
    /// 变更留痕(C# 原文):原实现解析 CustomExpression 字符串
    /// (BoolExprParser),用户裁定"废弃"——表达式解析器只能表达 AND/OR/NOT,
    /// 加新语义就要改语法,且报错信息差。现改由组合器表达:
    ///   * Custom 模式下,Conditions 列表中**直接放一个组合器**,
    ///     求值器把它当作一个条件求值;
    ///   * 若列表里没有组合器(旧数据),退化为 All 语义;
    ///   * CustomExpression 字段保留仅为兼容反序列化,**不再参与求值**。
    fn evaluate_custom(
        &self,
        conditions: &[ConditionHandle],
        mut result: ConditionResult,
    ) -> ConditionResult {
        // 情况 1:列表本身就是一个组合器(推荐用法)
        if conditions.len() == 1 {
            let trace = self.evaluate_single(&conditions[0]);
            result.traces.push(trace.clone());
            result.passed = trace.passed;

            if !trace.passed {
                result.structurally_broken = !trace.resolved;
                result.failed_condition_id = conditions[0].id().map(str::to_string);
                result.expected_value = Some(trace.description.clone());
                result.actual_value = Some(if trace.resolved {
                    format_actual(&trace)
                } else {
                    trace.actual_text.unwrap_or_else(|| "<无法判定>".into())
                });
            }
            return result;
        }

        // 情况 2:多个条件 = 隐式 AllOf(组合器未显式包装)
        if conditions.len() > 1 {
            return self.evaluate_all(conditions, result);
        }

        // 情况 3:无普通条件(旧数据可能只有 CustomExpression)
        //   表达式解析器已废弃 → 无法求值。保守取 false 并留下清晰证据。
        //   (Rust 侧 conditions.len()==0 在 evaluate 入口已提前返回 passed;
        //    此分支为 C# 语义留痕。)
        result.passed = false;
        result.failed_condition_id = Some("__custom__".into());
        result.expected_value = Some("组合器条件（AllOf / AnyOf / Not）".into());
        result.actual_value = Some("旧式字符串表达式已废弃，请改用组合器构造".into());
        result
    }

    fn evaluate_single(&self, c: &ConditionHandle) -> ConditionTrace {
        let mut trace = ConditionTrace {
            condition_id: c.id().map(str::to_string),
            description: safe_describe(c.as_ref()),
            resolved: false,
            actual: f64::NAN,
            actual_text: None,
            passed: false,
            note: None,
        };

        // 优先走可报告细节的实现(PathCondition / 组合器都实现了)
        if let Some(v) = c.evaluate_detail(&*self.ctx) {
            trace.resolved = v.status != ConditionStatus::Unknown;
            trace.passed = v.status == ConditionStatus::Match;
            trace.actual_text = v.actual;

            if let Some(actual) = &trace.actual_text {
                if let Ok(parsed) = actual.parse::<f64>() {
                    trace.actual = parsed;
                }
            }
            return trace;
        }

        // 只实现 is_match 的:bool 结果,无细节
        // 注意:此路径无法表达 Unknown,Resolved 恒为 true
        trace.resolved = true;
        trace.passed = c.is_match(&*self.ctx);
        trace
    }
}

/// Describe 是实现方提供的,不得让其 panic 破坏求值主流程
/// (C# 用 try/catch;Rust 侧 describe 契约不 panic,此处留文档)。
fn safe_describe(c: &dyn Condition) -> String {
    c.describe()
}

fn format_actual(trace: &ConditionTrace) -> String {
    if !trace.actual.is_nan() {
        return format_g6(trace.actual);
    }
    trace
        .actual_text
        .clone()
        .unwrap_or_else(|| "<无实际值>".into())
}

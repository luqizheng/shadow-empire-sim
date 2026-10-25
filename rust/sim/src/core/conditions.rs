//! `Conditions.cs`(接口驱动层)移植 —— 条件契约与三态求值结果。
//!
//! 分层纪律(硬约束,移植保持):
//!   * `Condition` trait   —— 条件语义。不含路径字符串。
//!   * `WorldContext`      —— 强类型世界查询。**不含 TryRead / 路径字符串**。
//!   * `PathCondition`     —— 存量 JSON 的适配器。路径字符串**只在这里**。
//!   * `PathResolver`      —— 路径 → 强类型查询的翻译。只有这一处认识路径语法。
//!
//! 求值纪律(硬约束,所有实现必须遵守):
//!   1. 纯函数:is_match 无副作用,不得修改 ctx / 世界状态
//!   2. 不消耗 PRNG(确定性 · ADR-0001)
//!   3. 同一世界状态下重复调用结果一致
//!   4. 引用的状态必须可被至少一个情报渠道探知(公理 2)
//!
//! 扩写指引:新增条件 = 新增一个 `Condition` 实现,
//! 而不是往枚举 / 解析器里加分支。

use std::any::Any;
use std::rc::Rc;

use crate::world::world_context::WorldContext;

/// 条件接口(ADR-0008 D6 · 接口化)。C# `ICondition`。
pub trait Condition {
    /// 条件标识。用于证据链留痕与失败定位。同一 ConditionSet 内应唯一。
    fn id(&self) -> Option<&str>;

    /// 人类可读描述(进证据链 / 因果链 UI)。
    /// 只描述玩家该看到的(公理 2)——不得泄漏未探知的世界真相。
    fn describe(&self) -> String;

    /// 求值。`true` = 满足。纯函数:可重复调用、无副作用、不消耗 PRNG。
    fn is_match(&self, ctx: &dyn WorldContext) -> bool;

    /// 带三态的求值(C# `IConditionDetail` 的 Rust 化,差异表 #8)。
    ///
    /// C# 用"可选接口"区分「只返回 bool 的条件」与「能报告证据的条件」;
    /// Rust 侧折成同一 trait 的可选方法:默认返回 `None`(= 未实现
    /// IConditionDetail,求值器走 is_match 路径,`Resolved` 恒为 true)。
    /// PathCondition / 组合器覆写为 `Some(verdict)`。
    fn evaluate_detail(&self, ctx: &dyn WorldContext) -> Option<ConditionVerdict> {
        let _ = ctx;
        None
    }

    /// 向下转型口(校验器判别 PathCondition 用;自定义实现返回 self)。
    fn as_any(&self) -> &dyn Any;

    /// 克隆(C# `IClonableCondition` 协议的折叠)。条件是纯函数 + 不可变
    /// 数据,`Rc::new(self.clone())` 即深拷贝语义;组合器覆写为逐子深拷贝。
    fn clone_condition(&self) -> Rc<dyn Condition>;
}

/// 共享条件句柄(C# `ICondition` 引用的对应物)。
pub type ConditionHandle = Rc<dyn Condition>;

/// 条件求值结果的三态(2026-09-21 新增)。
///
/// 旧实现里"路径读不到"与"读到 0 但条件不满足"都返回 false,上层无法区分
/// "目标不存在(结构性破坏)"与"目标存在但不达标"。三态把这个区分显式化,
/// 且**不依赖路径概念**——任何实现都可以报告 Unknown(如"该情报尚未探知")。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub enum ConditionStatus {
    /// 可判定且满足。
    #[default]
    Match,
    /// 可判定但不满足。
    Mismatch,
    /// 无法判定(引用的目标不存在 / 情报未探知 / 数据缺失)。
    /// 语义 = 结构性破坏信号,上层应判 Cancelled 而非 Waiting。
    Unknown,
}

/// 带状态的求值结果。`Condition` trait 只需 is_match;本结构供需要
/// 区分三态的实现使用。
#[derive(Debug, Clone, PartialEq, Eq, Default)]
pub struct ConditionVerdict {
    pub status: ConditionStatus,
    /// 实际值的人类可读形式(Mismatch 时填,供证据链)。
    pub actual: Option<String>,
    /// 期望值的人类可读形式(Mismatch 时填,供证据链)。
    pub expected: Option<String>,
}

impl ConditionVerdict {
    #[must_use]
    pub fn matched() -> Self {
        ConditionVerdict {
            status: ConditionStatus::Match,
            actual: None,
            expected: None,
        }
    }

    #[must_use]
    pub fn mismatch(actual: impl Into<String>, expected: impl Into<String>) -> Self {
        ConditionVerdict {
            status: ConditionStatus::Mismatch,
            actual: Some(actual.into()),
            expected: Some(expected.into()),
        }
    }

    #[must_use]
    pub fn unknown(note: impl Into<String>) -> Self {
        ConditionVerdict {
            status: ConditionStatus::Unknown,
            actual: Some(note.into()),
            expected: None,
        }
    }
}

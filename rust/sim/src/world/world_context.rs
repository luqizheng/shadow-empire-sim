//! `Conditions.cs` 中的 `WorldContext` 移植 —— 条件与游戏世界之间的**唯一**通道。
//!
//! 设计纪律(C# 原文,移植保持):
//!   * 只暴露强类型查询方法,**不暴露路径字符串解析**
//!   * "查询游戏中任意东西" = 需要新查询时**新增方法**,而不是扩展字符串解析器
//!   * **不得加 `TryRead(string)`** —— 那会把扩展性锁死在"路径字符串 + double"下
//!
//! dyn 安全性处理:C# 把泛型查询做成基类**非抽象**成员(泛型只落在方法上);
//! Rust 的 trait 方法不能带泛型(dyn 不安全),泛型面折叠到
//! [`crate::field_key::ErasedFieldKey`] 擦除读取 —— [`WorldContext::try_read_key`]
//! 默认 `None`(= C# `GetEntityObject` 默认返回 null 的"不支持"语义)。

use crate::field_key::{ErasedFieldKey, FieldKey};

/// 世界查询上下文契约。`WorldStateReader` 实现它;测试/调用方可自由实现。
pub trait WorldContext {
    // ---- 时间 ----

    /// 当前绝对 tick(单调递增,无物理时长;历法由调用方层负责)。
    fn tick(&self) -> i32;

    // ---- 实体 ----

    /// 实体是否曾登记过(死亡后仍为 true)。
    fn exists(&self, entity_id: Option<&str>) -> bool;

    /// 实体是否存活(未死亡、未解散)。"现在还在不在"的正确判定入口。
    fn is_alive(&self, entity_id: Option<&str>) -> bool;

    /// 实体是否已解散。
    fn is_dissolved(&self, entity_id: Option<&str>) -> bool;

    // ---- 实体值查询 ----

    /// 实体是否存在。
    fn entity_exists(&self, entity_id: Option<&str>) -> bool;

    /// 读取实体的一个数值字段。
    /// `None` = 实体或字段不存在(无法判定 → 结构性破坏信号)。
    /// `field` 是**调用方自定义的字段名**,引擎不提供字段名表。
    fn try_get_entity_value(&self, entity_id: Option<&str>, field: &str) -> Option<f64>;

    /// 擦除键读取(强类型查询面)。默认 `None` = 本实现不支持泛型查询
    /// (对应 C# `GetEntityObject` 虚方法默认 null)。
    fn try_read_key(&self, key: &dyn ErasedFieldKey, _entity_id: Option<&str>) -> Option<f64> {
        let _ = key;
        None
    }
}

// ============================================================================
// 便利封装(C# WorldContext 基类上的非抽象成员 → 自由函数)
// ============================================================================

/// 实体 + 数值门槛的常用断言(≥)。
#[must_use]
pub fn entity_value_at_least(
    ctx: &dyn WorldContext,
    entity_id: Option<&str>,
    field: &str,
    threshold: f64,
) -> bool {
    match ctx.try_get_entity_value(entity_id, field) {
        Some(v) => v >= threshold,
        None => false,
    }
}

/// 实体 + 数值门槛的常用断言(≤)。
#[must_use]
pub fn entity_value_at_most(
    ctx: &dyn WorldContext,
    entity_id: Option<&str>,
    field: &str,
    threshold: f64,
) -> bool {
    match ctx.try_get_entity_value(entity_id, field) {
        Some(v) => v <= threshold,
        None => false,
    }
}

/// `Option<&str>` 的判空辅助(C# `string.IsNullOrEmpty` 语义)。
#[must_use]
pub fn is_empty_or_none(s: Option<&str>) -> bool {
    match s {
        None => true,
        Some(v) => v.is_empty(),
    }
}

/// 强类型读字段(零反射)。C# `ctx.TryGet(field, id, out v)` 的对应物。
///
/// `None` = 实体不存在 / 类型不匹配 / 键未初始化。
/// 调用方据此报 `ConditionStatus::Unknown`。
pub fn ctx_try_get<T: 'static>(
    ctx: &dyn WorldContext,
    key: Option<&FieldKey<T>>,
    entity_id: Option<&str>,
) -> Option<f64> {
    let key = key?;
    if is_empty_or_none(entity_id) {
        return None;
    }
    ctx.try_read_key(key, entity_id)
}

/// 强类型读取 + 门槛断言(≥)。C# `ctx.ValueAtLeast(field, id, threshold)`。
pub fn ctx_value_at_least<T: 'static>(
    ctx: &dyn WorldContext,
    key: Option<&FieldKey<T>>,
    entity_id: Option<&str>,
    threshold: f64,
) -> bool {
    match ctx_try_get(ctx, key, entity_id) {
        Some(v) => v >= threshold,
        None => false,
    }
}

/// 强类型读取 + 上限断言(≤)。C# `ctx.ValueAtMost(field, id, threshold)`。
pub fn ctx_value_at_most<T: 'static>(
    ctx: &dyn WorldContext,
    key: Option<&FieldKey<T>>,
    entity_id: Option<&str>,
    threshold: f64,
) -> bool {
    match ctx_try_get(ctx, key, entity_id) {
        Some(v) => v <= threshold,
        None => false,
    }
}

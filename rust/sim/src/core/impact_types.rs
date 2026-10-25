//! `ImpactTypes.cs` 移植 —— 冲击事件与结算结果的数据形状(接缝协议)。
//!
//! **引擎对 `Type` / `TargetFaction` 的取值零知识**:只把数值原样回显,
//! 不解释、不校验、不分支。字段名 / 标签全由调用方定义(通用性纪律)。

/// 一次冲击事件(接缝协议字段)。
#[derive(Debug, Clone)]
pub struct ImpactEvent {
    /// 冲击类型(int 序数值;引擎零知识)。
    pub kind: i32,
    /// 目标派系倾向标签(int 序数值;引擎不消费,仅数据形状持有)。
    pub target_faction: i32,
    /// 目标主体 id(R-01:显式给出,不再从 Description 解析)。
    pub target_id: String,
    pub intensity: f32,
    pub source: crate::core::enums::EventSource,
    pub tick_number: i32,
    /// 人类可读说明(仅日志;引擎不解析)。
    pub description: Option<String>,
}

impl Default for ImpactEvent {
    fn default() -> Self {
        ImpactEvent {
            kind: 0,
            target_faction: 0,
            target_id: String::new(),
            intensity: 100.0,
            source: crate::core::enums::EventSource::Player,
            tick_number: 0,
            description: None,
        }
    }
}

/// 一次字段变化(接缝数据形状)。
///
/// 取值用 f32:世界史事实以 f32 位模式存储(见 `ImpactPipeline::append_state`),
/// 保持同精度可避免二次舍入。
#[derive(Debug, Clone, PartialEq)]
pub struct FieldChange {
    /// 调用方自定义的字段名。
    pub field: String,
    /// 结算前的取值。
    pub before: f32,
    /// 结算后的取值(写进世界史的就是这个)。
    pub after: f32,
    /// 可选的展示文本。`None` 时引擎按"前 -> 后"自行格式化(展示层职责)。
    pub text: Option<String>,
}

impl FieldChange {
    pub fn new(field: impl Into<String>, before: f32, after: f32) -> Self {
        FieldChange {
            field: field.into(),
            before,
            after,
            text: None,
        }
    }

    /// 是否发生了实际变化。未变化时引擎不写事实。
    #[must_use]
    pub fn changed(&self) -> bool {
        self.before != self.after
    }
}

/// 一次冲击的结算结果(接缝数据形状)。
///
/// 变化以 [`ImpactResult::changes`] 承载,**键完全由调用方定义**;
/// 引擎只负责"按键写事实 + 按键写历史行",不产生任何预设词汇。
#[derive(Debug, Clone, Default)]
pub struct ImpactResult {
    /// 承受本次冲击的主体 id(仅用作事实路径前缀,引擎不解释其含义)。
    pub target_id: Option<String>,
    /// 本次冲击造成的字段变化。未变化(`before == after`)的项不会写进世界史。
    pub changes: Vec<FieldChange>,
    /// 判定语:本次冲击为何成功/失败的一句话说明(作为 `ActionResolvedFact.reason` 写入)。
    pub verdict: Option<String>,
    /// 冲击类型回写(int 序数值;引擎原样透传,不解释取值)。
    pub kind: i32,
    /// 调用方自定义的形态标签(非空时入史)。
    pub prototype: Option<String>,
    /// 调用方自定义的结果标签(非空时入史)。
    pub outcome: Option<String>,
}

#[cfg(test)]
mod tests {
    use super::*;

    // 移植自 ImpactTypes 的行为语义(Changed 判定)
    #[test]
    fn field_change_changed_semantics() {
        let same = FieldChange::new("hawk", 3.0, 3.0);
        let diff = FieldChange::new("hawk", 3.0, 4.0);
        assert!(!same.changed());
        assert!(diff.changed());
    }
}

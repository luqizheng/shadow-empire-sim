//! `WorldState.cs` 移植 —— 世界状态抽象契约(栈一)。
//!
//! 引擎对世界状态的认知收敛到**三个机制契约**:种子(决定性根基)、
//! 当前 tick(时间基元)、取实体(返回调用方对象)。
//!
//! 引擎不关心的事(由调用方实现自己管):Entities 容器的具体类型、
//! SimRNG 的持有与域注册、历史快照 / 序列化 / 复制策略、任何游戏内容字段。
//!
//! 与 C# 的显式差异(PORTING.md):`GetEntity` 在 C# 返回 `object`,由
//! `WorldStateReader` 反射读字段;Rust 无反射,同名读取走
//! [`WorldState::try_read_field`](调用方按名自查,等价于"调用方自己实现反射")
//! 或注入的 `FieldBinder`(强类型,零反射首选)。

use std::any::Any;

/// 世界状态契约(栈一)。调用方实现;引擎通过 `Shared<dyn WorldState>` 共享。
pub trait WorldState {
    /// 世界种子(只读)。一局内不变;改种子 = 换一局 = 换实现实例。
    /// 引擎按 ADR-0001 D2 用此种子派生所有分域流(如 `tiebreak.<id>`)。
    fn seed(&self) -> i32;

    /// 当前绝对 tick。`WorldTick`-类装配组件在推进时 `+1`;其他代码读不写。
    /// 引擎不感知其物理时长(公理 5 / ADR-0001)。
    fn current_tick(&self) -> i32;

    /// 推进 tick(C# `CurrentTick { set }` 的对应物;仅装配组件调用)。
    fn set_current_tick(&mut self, tick: i32);

    /// 取指定 id 的实体对象。
    /// 实体不存在 = `None`(`WorldStateReader` 判为结构性破坏)。
    fn get_entity(&self, entity_id: &str) -> Option<&dyn Any>;

    /// 按名读取实体的数值字段 —— C# 反射退路的 Rust 对应物(差异表 #6)。
    ///
    /// C# 的 `TryReadEntityField` 用运行时反射找同名 public 属性/字段
    /// (只认 float/double/int);Rust 无反射,**字段名 → 数值**的映射由
    /// 调用方在本方法里自行实现(通常一个 `match`)。返回 `None` = 读不到
    /// (字段名拼错 / 类型不在白名单 —— 与 C# 反射静默失败同一语义,
    /// 最终表现为 `ConditionStatus::Unknown`)。
    /// 默认 `None` = 未提供同名读取(等价于"实体上没有可反射成员")。
    /// 注入 `FieldBinder` 后本方法仅作退路。
    fn try_read_field(&self, entity_id: &str, field: &str) -> Option<f64> {
        let _ = (entity_id, field);
        None
    }
}

/// 实体字段名常量(C# `EntityField`)。
pub mod entity_field {
    /// 引擎自带伪字段:由 `ctx.exists()` 供给,不经 binder。
    pub const EXISTS: &str = "exists";
    /// 引擎自带伪字段:由 `ctx.is_alive()` 供给,不经 binder。
    pub const ALIVE: &str = "alive";
}

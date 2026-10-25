//! `Enums.cs` 移植 —— 机制维度枚举。

/// 事件源分类(4 档 · sim 引擎核心数据形状)。
///
/// 本枚举是**机制维度**("事件从哪里来"的抽象分类,不含任何剧本内容)。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum EventSource {
    Player,
    ThirdParty,
    WorldAutonomy,
    SimEngineTrigger,
}

/// 优先级(ADR-0008 D8.1)。
///
/// 同 tick 排序键第 2 级:**5 档离散,强类型**,不允许跨档插值。
/// 排序:**高者先落地**(Critical 在前,Minimal 在后)——数值降序即排序方向。
/// 默认档 = `Medium`(=60)。
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash)]
pub enum PriorityLevel {
    Minimal = 20,
    Low = 40,
    Medium = 60,
    High = 80,
    Critical = 100,
}

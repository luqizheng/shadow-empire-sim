//! C# 异常 → Rust `Result` 的映射落点(全 crate 统一)。
//!
//! | C#                          | Rust                            |
//! |-----------------------------|---------------------------------|
//! | `SimConfigurationException` | [`SimError::Configuration`]     |
//! | `ArgumentException`         | [`SimError::InvalidArgument`]   |
//! | `ArgumentNullException`     | 不可表示 —— 引用非空由类型系统保证 |
//! | `InvalidOperationException`(重复登记/缺表等运行时状态错) | [`SimError::Configuration`] |
//! | `FileNotFoundException` / `InvalidDataException` | [`SimError::Data`] |
//! | `NotImplementedException`   | [`SimError::NotImplemented`]    |
//! | `CausalityViolationException` | [`SimError::Causality`]       |
//! | 算术陷阱(除零等)          | panic(与 C# 运行时崩溃等价)     |

use std::fmt;

/// 引擎错误类型。硬约束 5「不静默降级」的 Rust 侧对应物:
/// 缺配置 / 重复登记 / 越界参数一律返回 `Err`,不猜默认值。
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SimError {
    /// 参数越界 / 为空(对应 C# `ArgumentException`)。
    InvalidArgument(String),
    /// 配置缺失 / 重复登记 / 装配错误 / 运行时状态错
    /// (对应 C# `SimConfigurationException` 与运行时状态类 `InvalidOperationException`)。
    Configuration(String),
    /// 数据 / IO 错误:文件缺失、JSON 结构错(对应 C# `FileNotFoundException` /
    /// `InvalidDataException`)。
    Data(String),
    /// 因果链断裂:事实引用了不存在的上游(对应 `CausalityViolationException`)。
    Causality(String),
    /// 明确未实现(对应 `NotImplementedException`,如 seed 解析已下沉调用方)。
    NotImplemented(String),
}

impl fmt::Display for SimError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            SimError::InvalidArgument(m) => write!(f, "invalid argument: {m}"),
            SimError::Configuration(m) => write!(f, "configuration error: {m}"),
            SimError::Data(m) => write!(f, "data error: {m}"),
            SimError::Causality(m) => write!(f, "causality violation: {m}"),
            SimError::NotImplemented(m) => write!(f, "not implemented: {m}"),
        }
    }
}

impl std::error::Error for SimError {}

/// 共享可变引擎对象的句柄(C# 对象图共享的 Rust 对应物)。
///
/// 引擎内核为单线程确定性模拟(与 C# 侧一致);C# 里"多个组件持有同一个
/// 可变对象"的形态在这里用 `Rc<RefCell<T>>` 忠实翻译 —— 违反借用规则的
/// 重入会在运行时 panic(与 C# 的重入死锁同级,非静默)。
/// Bevy 集成侧如需跨线程,应把整段模拟装进独立线程而不是改散内部结构。
pub type Shared<T> = std::rc::Rc<std::cell::RefCell<T>>;

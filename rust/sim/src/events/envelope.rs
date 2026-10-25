//! `MessageEnvelope.cs` 移植 —— 消息信封。
//!
//! 关键不变量:
//!   1. Id 全局唯一 —— 由 (worldSeed, tick, seq) 确定性派生,不依赖集合顺序
//!   2. `IssuedAt <= ArrivesAt` —— 任何消息至少延迟 0 tick
//!   3. 取消永不修改信封 —— 在世界史上追加一条"它被取消"的新事实
//!   4. Payload 是 [`PayloadRef`](引用),不是裸对象 —— 引擎不解析载荷

use crate::error::SimError;
use crate::world::fact::CauseRef;

/// 载荷引用(ADR-0009 D1)。
///
/// 引擎不解析载荷内容 —— 只持有 (schema, content_id, size_bytes)。
/// 由调用方负责 content_id → JSON 字节的查表。
///
/// 与 C# 的差异:C# `default(PayloadRef)`(schema=null)在"查无此字段"时出现;
/// Rust 侧用 `Option<PayloadRef>` 表达"查无",本结构自身 schema 非空。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct PayloadRef {
    /// 载荷模式,如 "rumor.v3" / "decree.v2" / "attack.v1"。
    pub schema: String,
    /// 调用方序列化层中的内容索引。
    pub content_id: i64,
    /// 字节大小(用于预算检查);引擎不据此解析内容。
    pub size_bytes: i32,
}

impl PayloadRef {
    /// 空载荷 —— 用于"只关心事件类型,不关心内容"的场合。
    #[must_use]
    pub fn empty(schema: impl Into<String>) -> Self {
        PayloadRef {
            schema: schema.into(),
            content_id: 0,
            size_bytes: 0,
        }
    }
}

impl std::fmt::Display for PayloadRef {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(
            f,
            "PayloadRef({}#{}, {}B)",
            self.schema, self.content_id, self.size_bytes
        )
    }
}

/// 消息 id(64 位,确定性派生)。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct MessageId {
    pub value: u64,
}

impl MessageId {
    /// 确定性派生:高 32 位 = tick,中 16 位 = seq,低 16 位 = worldSeed 派生前缀。
    /// 保证同 (seed, tick, seq) 必得同一 id —— 回放确定性(ADR-0001 D7)。
    ///
    /// # Errors
    /// seq 越界(C# 抛 `SimConfigurationException`)。
    pub fn new_id(world_seed: i32, tick: i32, seq: i32) -> Result<Self, SimError> {
        if !(0..=i32::from(u16::MAX)).contains(&seq) {
            return Err(SimError::Configuration(format!(
                "Message seq {seq} out of range [0, {}]",
                u16::MAX
            )));
        }
        Ok(Self::from_parts(world_seed, tick, seq))
    }

    /// 不带 seq 校验的派生(供 golden 对拍与测试)。
    #[must_use]
    pub(crate) fn from_parts(world_seed: i32, tick: i32, seq: i32) -> Self {
        let high = (tick as u32 as u64) << 32;
        let mid = u64::from(seq as u16) << 16;
        let low = u64::from(crate::compat::fnv1a16(world_seed, Some("msg")) as u16);
        MessageId {
            value: high | mid | low,
        }
    }
}

impl std::fmt::Display for MessageId {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Msg#0x{:016X}", self.value)
    }
}

/// 可信度三档(与既有 Message 契约的 fidelity 同构)。
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash)]
pub enum TrustLevel {
    /// 不可信 —— 传闻级别。
    Low = 0,
    /// 部分可信 —— 转述级别。
    Medium = 1,
    /// 可信 —— 直递/亲见级别。
    High = 2,
}

/// 消息信封(ADR-0009 D2)。
///
/// **不可变**:构造后字段只读。撤回/拦截不修改本对象,而是通过
/// `EventRouter::cancel` 在**世界史**上追加一条 `MessageCancelledFact`。
///
/// 与 C# 的差异:`To` / `ArrivesAt` / `Trust` 在 C# 是 `internal set`
/// (路由阶段回填);Rust 侧把它们折进构造参数 —— 信封一经构造即定型,
/// 路由前探测用的信封 `to` 传 0。
#[derive(Debug, Clone)]
pub struct MessageEnvelope {
    pub id: MessageId,
    /// 发件主体。内部触发时可为 0。
    pub from: i32,
    /// 收件主体。路由前可为 0(由 `RoutePlanner` 填)。
    pub to: i32,
    /// 消息种类,如 "decree" / "rumor" / "attack" / "envoy"。
    pub kind: String,
    pub payload: PayloadRef,
    /// 发出 tick。
    pub issued_at: i32,
    /// 预计到达 tick(路由阶段计算)。
    pub arrives_at: i32,
    pub trust: TrustLevel,
    /// 世界史里的因果指针 —— 哪条事实导致它被发出去。
    pub cause: CauseRef,
}

impl MessageEnvelope {
    /// 构造消息信封。
    ///
    /// # Errors
    /// id 为 0 / `arrives_at < issued_at`(C# 抛 `SimConfigurationException`)。
    #[allow(clippy::too_many_arguments)] // C# 构造签名保真
    pub fn new(
        id: MessageId,
        from: i32,
        to: i32,
        kind: impl Into<String>,
        payload: PayloadRef,
        issued_at: i32,
        arrives_at: i32,
        trust: TrustLevel,
        cause: CauseRef,
    ) -> Result<Self, SimError> {
        if id.value == 0 {
            return Err(SimError::Configuration(
                "MessageEnvelope.Id must be non-zero".into(),
            ));
        }
        if arrives_at < issued_at {
            return Err(SimError::Configuration(format!(
                "MessageEnvelope.ArrivesAt({arrives_at}) < IssuedAt({issued_at})"
            )));
        }
        Ok(MessageEnvelope {
            id,
            from,
            to,
            kind: kind.into(),
            payload,
            issued_at,
            arrives_at,
            trust,
            cause,
        })
    }
}

impl std::fmt::Display for MessageEnvelope {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(
            f,
            "{} {}->{} kind={} arrive@{} trust={:?}",
            self.id, self.from, self.to, self.kind, self.arrives_at, self.trust
        )
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn message_id_deterministic_and_ranged() {
        let a = MessageId::new_id(42, 7, 3).unwrap();
        let b = MessageId::new_id(42, 7, 3).unwrap();
        assert_eq!(a, b);
        assert!(MessageId::new_id(42, 7, 70_000).is_err());
        assert!(MessageId::new_id(42, 7, -1).is_err());
    }

    #[test]
    fn envelope_validates_arrival_not_before_issue() {
        let id = MessageId::from_parts(1, 5, 0);
        assert!(MessageId::new_id(1, 5, 0).is_ok());
        assert!(MessageEnvelope::new(
            id,
            1,
            0,
            "decree",
            PayloadRef::empty("x.v1"),
            5,
            4,
            TrustLevel::High,
            CauseRef::NONE
        )
        .is_err());
        assert!(MessageEnvelope::new(
            id,
            1,
            0,
            "decree",
            PayloadRef::empty("x.v1"),
            5,
            5,
            TrustLevel::High,
            CauseRef::NONE
        )
        .is_ok());
    }
}

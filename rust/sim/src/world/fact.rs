//! `WorldFact.cs` 移植 —— append-only 事实与因果链。
//!
//! 关键不变量(硬约束,不得因移植放松):
//!   1. 事实只增不改。撤回/拦截/失败 都是**新事实**,不是旧事实的修改。
//!   2. 每条事实带 `cause` → 形成有向无环图(因果链)。
//!   3. 值一律用 `PayloadRef`,引擎不解析载荷内容。
//!   4. 不写入"过去"的事实(at < current_tick)—— 报错。

use std::any::Any;
use std::collections::HashMap;
use std::rc::Rc;

use crate::core::enums::EventSource;
use crate::events::envelope::{MessageId, PayloadRef};
use crate::world::relation_key::RelationKey;

/// 事实 id(64 位,确定性派生)。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct FactId {
    pub value: u64,
}

impl FactId {
    /// 高 32 位 = tick,中 16 位 = seq,低 16 位 = worldSeed 派生前缀。
    #[must_use]
    pub fn new_id(world_seed: i32, tick: i32, seq: i32) -> Self {
        let high = (tick as u32 as u64) << 32;
        let mid = u64::from((seq & 0xFFFF) as u16) << 16;
        let low = u64::from(crate::compat::fnv1a16(world_seed, Some("fact")) as u16);
        FactId {
            value: high | mid | low,
        }
    }
}

impl std::fmt::Display for FactId {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "Fact#0x{:016X}", self.value)
    }
}

/// 因果指针的种类。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum CauseKind {
    /// 无上游(世界初态 / 玩家直接操作)。
    None = 0,
    Fact = 1,
    Action = 2,
    Message = 3,
}

/// 因果指针(ADR-0011 D3)。每条事实通过它指向"触发它的上游"。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct CauseRef {
    pub kind: CauseKind,
    /// FactId / MessageId / ActionId 的 u64 形式。
    pub ref_: u64,
}

impl CauseRef {
    pub const NONE: CauseRef = CauseRef {
        kind: CauseKind::None,
        ref_: 0,
    };

    #[must_use]
    pub fn from_fact(id: FactId) -> Self {
        CauseRef {
            kind: CauseKind::Fact,
            ref_: id.value,
        }
    }

    #[must_use]
    pub fn from_message(id: MessageId) -> Self {
        CauseRef {
            kind: CauseKind::Message,
            ref_: id.value,
        }
    }

    #[must_use]
    pub fn from_action(action_id: i32) -> Self {
        CauseRef {
            kind: CauseKind::Action,
            ref_: u64::from(action_id as u32),
        }
    }

    #[must_use]
    pub fn is_none(&self) -> bool {
        self.kind == CauseKind::None || self.ref_ == 0
    }
}

impl std::fmt::Display for CauseRef {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        if self.is_none() {
            write!(f, "Cause(none)")
        } else {
            write!(f, "Cause({:?}:0x{:016X})", self.kind, self.ref_)
        }
    }
}

/// 变更算子。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum MutationOp {
    Set = 0,
    Add = 1,
    Remove = 2,
}

impl std::fmt::Display for MutationOp {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            MutationOp::Set => write!(f, "Set"),
            MutationOp::Add => write!(f, "Add"),
            MutationOp::Remove => write!(f, "Remove"),
        }
    }
}

/// 世界事实契约(ADR-0011 D1)。
///
/// 引擎内置 6 类事实;**调用方可派生新类型**(实现本 trait 即可)。
/// 所有事实 append-only。
pub trait WorldFact {
    fn id(&self) -> FactId;
    /// 写入时的 tick(不写入过去)。
    fn at(&self) -> i32;
    /// 触发本事实的上游。
    fn cause(&self) -> CauseRef;
    /// 人类可读的简短描述(供 UI / 日志)。
    fn describe(&self) -> String;
    /// 向下转型口(引擎投影时判别内置事实类型用;自定义实现返回 self)。
    fn as_any(&self) -> &dyn Any;
}

pub type FactHandle = Rc<dyn WorldFact>;

/// 决议落定事实 —— 一个 ResolvedAction 的最终判定。
#[derive(Debug, Clone)]
pub struct ActionResolvedFact {
    pub id: FactId,
    pub at: i32,
    pub cause: CauseRef,
    pub action_id: i32,
    pub from: i32,
    pub schema: String,
    pub succeeded: bool,
    pub reason: Option<String>,
}

impl ActionResolvedFact {
    #[allow(clippy::too_many_arguments)]
    pub fn new(
        id: FactId,
        at: i32,
        cause: CauseRef,
        action_id: i32,
        from: i32,
        schema: impl Into<String>,
        succeeded: bool,
        reason: Option<String>,
    ) -> Self {
        ActionResolvedFact {
            id,
            at,
            cause,
            action_id,
            from,
            schema: schema.into(),
            succeeded,
            reason,
        }
    }
}

impl WorldFact for ActionResolvedFact {
    fn id(&self) -> FactId {
        self.id
    }
    fn at(&self) -> i32 {
        self.at
    }
    fn cause(&self) -> CauseRef {
        self.cause
    }
    fn describe(&self) -> String {
        format!(
            "行动{}({}) {} by agent{}{}",
            self.action_id,
            self.schema,
            if self.succeeded { "成功" } else { "失败" },
            self.from,
            self.reason
                .as_ref()
                .map_or(String::new(), |r| format!(" — {r}"))
        )
    }
    fn as_any(&self) -> &dyn Any {
        self
    }
}

/// 状态变更事实 —— IImpactResolver.Mutations 的落地。
#[derive(Debug, Clone)]
pub struct StateChangedFact {
    pub id: FactId,
    pub at: i32,
    pub cause: CauseRef,
    /// 被改字段的路径,如 "agents.42.HP"。
    pub subject_path: String,
    pub op: MutationOp,
    /// 新值(引用,引擎不解析)。
    pub value: PayloadRef,
}

impl WorldFact for StateChangedFact {
    fn id(&self) -> FactId {
        self.id
    }
    fn at(&self) -> i32 {
        self.at
    }
    fn cause(&self) -> CauseRef {
        self.cause
    }
    fn describe(&self) -> String {
        format!("{} {} = {}", self.subject_path, self.op, self.value)
    }
    fn as_any(&self) -> &dyn Any {
        self
    }
}

/// 消息发出事实 —— EventRouter.Send 的写入。
#[derive(Debug, Clone)]
pub struct MessageIssuedFact {
    pub id: FactId,
    pub at: i32,
    pub cause: CauseRef,
    pub message_id: MessageId,
    pub from: i32,
    pub to: i32,
    pub arrives_at: i32,
}

impl WorldFact for MessageIssuedFact {
    fn id(&self) -> FactId {
        self.id
    }
    fn at(&self) -> i32 {
        self.at
    }
    fn cause(&self) -> CauseRef {
        self.cause
    }
    fn describe(&self) -> String {
        format!(
            "消息 {}: {}->{} @{}",
            self.message_id, self.from, self.to, self.arrives_at
        )
    }
    fn as_any(&self) -> &dyn Any {
        self
    }
}

/// 消息取消事实 —— 撤回/拦截。**旧消息不被删除**,这条是新事实。
#[derive(Debug, Clone)]
pub struct MessageCancelledFact {
    pub id: FactId,
    pub at: i32,
    pub cause: CauseRef,
    pub message_id: MessageId,
    pub reason: Option<String>,
}

impl WorldFact for MessageCancelledFact {
    fn id(&self) -> FactId {
        self.id
    }
    fn at(&self) -> i32 {
        self.at
    }
    fn cause(&self) -> CauseRef {
        self.cause
    }
    fn describe(&self) -> String {
        format!(
            "消息 {} 被取消({})",
            self.message_id,
            self.reason.as_deref().unwrap_or("<无理由>")
        )
    }
    fn as_any(&self) -> &dyn Any {
        self
    }
}

/// 关系变更事实 —— 势力关系/外交。
#[derive(Debug, Clone)]
pub struct RelationChangedFact {
    pub id: FactId,
    pub at: i32,
    pub cause: CauseRef,
    pub key: RelationKey,
    pub prev: Option<String>,
    pub new: String,
}

impl WorldFact for RelationChangedFact {
    fn id(&self) -> FactId {
        self.id
    }
    fn at(&self) -> i32 {
        self.at
    }
    fn cause(&self) -> CauseRef {
        self.cause
    }
    fn describe(&self) -> String {
        format!(
            "关系 {}: {} -> {}",
            self.key,
            self.prev.as_deref().unwrap_or("<无>"),
            self.new
        )
    }
    fn as_any(&self) -> &dyn Any {
        self
    }
}

/// 主体私有状态变更事实 —— 战略层 LLM 写的"自我规划"等。
#[derive(Debug, Clone)]
pub struct AgentSelfStateChangedFact {
    pub id: FactId,
    pub at: i32,
    pub cause: CauseRef,
    pub subject: i32,
    pub field: String,
    pub value: PayloadRef,
}

impl WorldFact for AgentSelfStateChangedFact {
    fn id(&self) -> FactId {
        self.id
    }
    fn at(&self) -> i32 {
        self.at
    }
    fn cause(&self) -> CauseRef {
        self.cause
    }
    fn describe(&self) -> String {
        format!("agent{}.{} = {}", self.subject, self.field, self.value)
    }
    fn as_any(&self) -> &dyn Any {
        self
    }
}

/// `EventSource` 的分类字段仅为对齐 C# 留痕 —— 事实流不持有它(引擎零知识)。
/// (C# 侧该信息由调用方标签承载;此处不再重复。)
pub type EventSourceTag = EventSource;

/// 因果链遍历器(ADR-0011 D4) —— 从任一事实回溯到根因。
pub struct CausalChain {
    by_id: HashMap<u64, FactHandle>,
}

impl CausalChain {
    #[must_use]
    pub fn new(history: &[FactHandle]) -> Self {
        let mut by_id = HashMap::with_capacity(history.len());
        for f in history {
            by_id.insert(f.id().value, Rc::clone(f));
        }
        CausalChain { by_id }
    }

    /// 从 `start` 回溯到根因。返回链序(从最新到最旧)。
    /// 若因果断裂(指向不存在的事实),链在此终止,完整性由 [`CausalChain::is_complete`] 反映。
    #[must_use]
    pub fn trace_back(&self, start: FactId) -> Vec<FactHandle> {
        let mut chain = Vec::new();
        let mut seen = std::collections::HashSet::new();
        let mut cursor = start;

        while cursor.value != 0 && seen.insert(cursor.value) {
            let Some(f) = self.by_id.get(&cursor.value) else {
                break;
            };
            chain.push(Rc::clone(f));
            if f.cause().kind != CauseKind::Fact {
                break;
            }
            cursor = FactId {
                value: f.cause().ref_,
            };
        }

        chain
    }

    /// 从 `start` 出发,能否追到无上游的根因。
    #[must_use]
    pub fn is_complete(&self, start: FactId) -> bool {
        for f in self.trace_back(start) {
            if f.cause().kind == CauseKind::Fact && !self.by_id.contains_key(&f.cause().ref_) {
                return false;
            }
        }
        true
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fact_and_message_ids_deterministic() {
        assert_eq!(
            FactId::new_id(42, 7, 1),
            FactId::new_id(42, 7, 1),
            "同 (seed,tick,seq) 必得同一 id"
        );
        assert_ne!(FactId::new_id(42, 7, 1), FactId::new_id(42, 7, 2));
        assert_ne!(FactId::new_id(42, 7, 1), FactId::new_id(43, 7, 1));
    }

    #[test]
    fn causal_chain_traces_and_detects_breaks() {
        let a: FactHandle = Rc::new(ActionResolvedFact::new(
            FactId::new_id(1, 1, 1),
            1,
            CauseRef::NONE,
            1,
            1,
            "op",
            true,
            None,
        ));
        let b: FactHandle = Rc::new(ActionResolvedFact::new(
            FactId::new_id(1, 2, 1),
            2,
            CauseRef::from_fact(a.id()),
            2,
            1,
            "op",
            true,
            None,
        ));
        // d 指向不存在的事实 → 因果链断裂
        let d: FactHandle = Rc::new(ActionResolvedFact::new(
            FactId::new_id(1, 3, 1),
            3,
            CauseRef::from_fact(FactId::new_id(9, 9, 9)),
            3,
            1,
            "op",
            true,
            None,
        ));

        let chain = CausalChain::new(&[Rc::clone(&a), Rc::clone(&b), Rc::clone(&d)]);
        assert_eq!(chain.trace_back(b.id()).len(), 2);
        assert!(chain.is_complete(b.id()));
        assert!(!chain.is_complete(d.id()), "指向不存在事实 → 不完整");
        // C# 语义留痕:起点不在史中 → 空链,IsComplete 恒真(空集全称量词)
        assert!(chain.trace_back(FactId::new_id(9, 9, 9)).is_empty());
        assert!(chain.is_complete(FactId::new_id(9, 9, 9)));
    }
}

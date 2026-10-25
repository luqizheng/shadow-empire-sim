//! `SimWorld.cs` 移植 —— 栈二:事实流与派生视图。
//!
//! 命名留痕(C# 原文):本类型最初命名为 `WorldContext`,但引擎已有
//! `WorldContext`(条件求值的查询契约),两者语义不同(查询契约 vs 事实流),
//! 故改名 `SimWorld`。
//!
//! 关键不变量:
//!   1. append-only:history 只增。撤回/拦截/失败 都是新事实。
//!   2. 派生状态 = 投影:一切"当前世界状态"从事实流重算,不维护主状态对象。
//!   3. view 缓存只在 `advance()` 清;append 不触发重算。
//!   4. 朝会期间 view 冻结(snapshot_for_council)—— AI/玩家决策只入队,不改 view。

use std::cell::RefCell;
use std::collections::{BTreeMap, HashSet};
use std::rc::Rc;

use crate::compat::ordinal_cmp;
use crate::error::SimError;
use crate::events::envelope::{MessageId, PayloadRef};
use crate::world::fact::{
    AgentSelfStateChangedFact, CausalChain, CauseKind, FactHandle, FactId, MessageCancelledFact,
    RelationChangedFact,
};
use crate::world::relation_key::RelationKey;

const FNV_OFFSET64: u64 = 14_695_981_039_346_656_037;
const FNV_PRIME64: u64 = 1_099_511_628_211;
/// 段分隔标记 —— 防止不同段的字节流拼接后互相冒充。
const FNV_SEGMENT_MARKER: u64 = 0x5E;

/// 关系值(引擎不解释语义,只当字符串标签)。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Relation {
    pub kind: String,
}

impl Relation {
    pub fn new(kind: impl Into<String>) -> Self {
        Relation { kind: kind.into() }
    }
}

impl std::fmt::Display for Relation {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(f, "{}", self.kind)
    }
}

/// 世界视图 —— 从事实流派生的只读快照(ADR-0011 D2)。
pub struct WorldView {
    pub at: i32,
    relations: BTreeMap<RelationKey, Relation>,
    agent_fields: BTreeMap<i32, BTreeMap<String, PayloadRef>>,
}

impl WorldView {
    pub(crate) fn new(
        at: i32,
        relations: BTreeMap<RelationKey, Relation>,
        agent_fields: BTreeMap<i32, BTreeMap<String, PayloadRef>>,
    ) -> Self {
        WorldView {
            at,
            relations,
            agent_fields,
        }
    }

    /// 取主体间关系;无记录返回 `None`。
    #[must_use]
    pub fn relation(&self, agent_a: i32, agent_b: i32) -> Option<&Relation> {
        self.relations.get(&RelationKey::new(agent_a, agent_b))
    }

    /// 取主体私有字段;无记录返回 `None`(C# 返回 default(PayloadRef),
    /// Rust 用 Option 显式化 —— 见差异表)。
    #[must_use]
    pub fn agent_field(&self, agent_id: i32, field: &str) -> Option<PayloadRef> {
        self.agent_fields.get(&agent_id)?.get(field).cloned()
    }

    #[must_use]
    pub fn relation_count(&self) -> usize {
        self.relations.len()
    }

    /// 视图哈希 —— 决策缓存 / 画像缓存的 key 组成部分。
    ///
    /// 覆盖范围:`at` + 关系集合 + **主体私有字段集合**。三段之间有分隔标记,
    /// 任一段变化都会改变哈希 —— 这是 `TickScopedViewCache` / `DecisionCacheKey` /
    /// `DisposableTargetProfileCache` 赖以失效的前提。
    ///
    /// 变更留痕(C# 原文):此前实现只哈希关系集合,主体字段从未被读取,
    /// 后果是"仅主体私有字段变化"的世界哈希相同 ⇒ 缓存都不失效 ⇒ 主体拿着
    /// 过期视图做决策。本移植按修正后的完整算法逐位复刻。
    #[must_use]
    pub fn compute_hash(&self) -> u64 {
        let mut h = FNV_OFFSET64;
        h = (h ^ u64::from(self.at as u32)).wrapping_mul(FNV_PRIME64);

        // —— 第 1 段:关系集合(按 RelationKey.Value 升序 = 全序)——
        for (k, rel) in &self.relations {
            h = (h ^ k.value).wrapping_mul(FNV_PRIME64);
            h = mix_string(h, &rel.kind);
        }

        // —— 第 2 段:主体私有字段(subjectId 升序 + 字段名序数升序)——
        h = (h ^ FNV_SEGMENT_MARKER).wrapping_mul(FNV_PRIME64);
        for (subject, fields) in &self.agent_fields {
            h = (h ^ u64::from(*subject as u32)).wrapping_mul(FNV_PRIME64);
            let mut names: Vec<&String> = fields.keys().collect();
            names.sort_by(|a, b| ordinal_cmp(a, b));
            for name in names {
                let v = &fields[name];
                h = mix_string(h, name);
                h = mix_string(h, &v.schema);
                h = (h ^ (v.content_id as u64)).wrapping_mul(FNV_PRIME64);
                h = (h ^ u64::from(v.size_bytes as u32)).wrapping_mul(FNV_PRIME64);
            }
        }
        h
    }
}

/// 把一个字符串按 UTF-8 字节混入 FNV 累加器。
fn mix_string(mut h: u64, s: &str) -> u64 {
    for b in s.as_bytes() {
        h = (h ^ u64::from(*b)).wrapping_mul(FNV_PRIME64);
    }
    h
}

/// 世界状态核心(ADR-0011 D5)。引擎唯一的真相来源。
pub struct SimWorld {
    world_seed: i32,
    history: Vec<FactHandle>,
    fact_ids: HashSet<u64>,
    cancelled_messages: HashSet<u64>,
    cached_view: Option<Rc<WorldView>>,
    frozen_snapshot: Option<Rc<WorldView>>, // 朝会期间非 None
    current_tick: i32,
    fact_seq: i32,
}

impl SimWorld {
    pub fn new(world_seed: i32) -> Self {
        SimWorld::new_at(world_seed, 0)
    }

    pub fn new_at(world_seed: i32, start_tick: i32) -> Self {
        SimWorld {
            world_seed,
            history: Vec::with_capacity(1024),
            fact_ids: HashSet::new(),
            cancelled_messages: HashSet::new(),
            cached_view: None,
            frozen_snapshot: None,
            current_tick: start_tick,
            fact_seq: 0,
        }
    }

    #[must_use]
    pub fn current_tick(&self) -> i32 {
        self.current_tick
    }

    #[must_use]
    pub fn world_seed(&self) -> i32 {
        self.world_seed
    }

    #[must_use]
    pub fn history(&self) -> &[FactHandle] {
        &self.history
    }

    #[must_use]
    pub fn fact_count(&self) -> usize {
        self.history.len()
    }

    /// 世界史的因果链索引(按需构建)。
    #[must_use]
    pub fn causal_chain(&self) -> CausalChain {
        CausalChain::new(&self.history)
    }

    /// 派生新的 FactId(同 tick 内单调递增)。
    pub fn next_fact_id(&mut self) -> FactId {
        let id = FactId::new_id(self.world_seed, self.current_tick, self.fact_seq);
        self.fact_seq += 1;
        id
    }

    /// 追加事实 —— 唯一写入口。
    ///
    /// # Errors
    /// ① 不写过去 ② Id 不重复(`Configuration`)③ Cause 指向上游存在
    /// (`Causality`)。
    pub fn append(&mut self, fact: FactHandle) -> Result<FactId, SimError> {
        if fact.at() < self.current_tick {
            return Err(SimError::Configuration(format!(
                "Cannot append fact at past tick: fact.At={} < CurrentTick={}",
                fact.at(),
                self.current_tick
            )));
        }
        if !self.fact_ids.insert(fact.id().value) {
            return Err(SimError::Configuration(format!(
                "Duplicate fact id: {}",
                fact.id()
            )));
        }
        if fact.cause().kind == CauseKind::Fact && !self.fact_ids.contains(&fact.cause().ref_) {
            return Err(SimError::Causality(format!(
                "Fact {} references non-existent upstream fact 0x{:016X}",
                fact.id(),
                fact.cause().ref_
            )));
        }

        // 取消事实要投影到"取消集合",让在途队列能过滤
        if let Some(cancel) = fact.as_any().downcast_ref::<MessageCancelledFact>() {
            self.cancelled_messages.insert(cancel.message_id.value);
        }

        self.history.push(fact);
        Ok(self.history.last().expect("刚 push").id())
    }

    /// 该消息是否已被取消(撤回/拦截)。
    #[must_use]
    pub fn is_cancelled(&self, id: MessageId) -> bool {
        self.cancelled_messages.contains(&id.value)
    }

    /// 取消集合快照(InFlightQueue.pull 过滤用;批读取避免逐条借 world)。
    #[must_use]
    pub fn cancelled_snapshot(&self) -> HashSet<u64> {
        self.cancelled_messages.clone()
    }

    /// 当前 tick 的派生视图。
    ///
    /// **朝会冻结**:若快照存在,直接返回冻结快照 —— AI LLM 决策结果只入
    /// ActionQueue,不改 view,玩家读到的是稳定快照。
    #[must_use]
    pub fn view(&mut self) -> Rc<WorldView> {
        if let Some(frozen) = &self.frozen_snapshot {
            return Rc::clone(frozen);
        }
        if self.cached_view.is_none() {
            self.cached_view = Some(Rc::new(self.derive(self.current_tick)));
        }
        Rc::clone(self.cached_view.as_ref().expect("刚派生"))
    }

    /// 朝会开始 —— 拍下 view 快照并冻结。
    pub fn snapshot_for_council(&mut self) -> Rc<WorldView> {
        let snapshot = Rc::new(self.derive(self.current_tick));
        self.frozen_snapshot = Some(Rc::clone(&snapshot));
        snapshot
    }

    /// 朝会是否处于冻结状态。
    #[must_use]
    pub fn is_council_frozen(&self) -> bool {
        self.frozen_snapshot.is_some()
    }

    /// 朝会结束 —— 清快照,清 view 缓存。**不推进 tick**;
    /// 推进由 `advance` 单独调用(便于 Impact 阶段先落地再推进)。
    pub fn end_council(&mut self) {
        self.frozen_snapshot = None;
        self.cached_view = None;
    }

    /// 推进 tick —— 清 view 缓存(唯一失效点)。
    pub fn advance(&mut self) {
        self.current_tick += 1;
        self.cached_view = None;
        self.fact_seq = 0;
    }

    /// 调试:强制重算 view。
    pub fn invalidate_view(&mut self) {
        self.cached_view = None;
    }

    /// 投影:重放事实流派生关系与主体字段。
    fn derive(&self, at: i32) -> WorldView {
        let mut relations: BTreeMap<RelationKey, Relation> = BTreeMap::new();
        let mut agent_fields: BTreeMap<i32, BTreeMap<String, PayloadRef>> = BTreeMap::new();

        for f in &self.history {
            if f.at() > at {
                break; // 历史有序(At 单调不减),可提前终止
            }
            if let Some(rel) = f.as_any().downcast_ref::<RelationChangedFact>() {
                relations.insert(rel.key, Relation::new(rel.new.clone()));
                continue;
            }
            if let Some(self_fact) = f.as_any().downcast_ref::<AgentSelfStateChangedFact>() {
                agent_fields
                    .entry(self_fact.subject)
                    .or_default()
                    .insert(self_fact.field.clone(), self_fact.value.clone());
            }
        }

        WorldView::new(at, relations, agent_fields)
    }

    /// 人类可读的世界史摘要(最近 N 条)。
    #[must_use]
    pub fn dump(&self, last_n: usize) -> String {
        let start = self.history.len().saturating_sub(last_n);
        let mut out = String::new();
        for f in &self.history[start..] {
            out.push_str(&format!("[t={}] {}  {}\n", f.at(), f.id(), f.describe()));
        }
        out
    }
}

/// `Shared<SimWorld>` 句柄(EventRouter / SimLoop / ImpactPipeline 共享)。
pub type SharedSimWorld = Rc<RefCell<SimWorld>>;

#[cfg(test)]
mod tests {
    use super::*;
    use crate::world::fact::{ActionResolvedFact, CauseRef};

    #[test]
    fn append_validates_past_duplicate_and_causality() {
        let mut w = SimWorld::new(1);
        let ok: FactHandle = Rc::new(ActionResolvedFact::new(
            FactId::new_id(1, 0, 0),
            0,
            CauseRef::NONE,
            1,
            1,
            "op",
            true,
            None,
        ));
        w.append(ok).unwrap();

        // 推进后写 At=0 → 过去
        w.advance();
        let past: FactHandle = Rc::new(ActionResolvedFact::new(
            FactId::new_id(1, 0, 2),
            0,
            CauseRef::NONE,
            3,
            1,
            "op",
            true,
            None,
        ));
        assert!(w.append(past).is_err(), "At=0 < CurrentTick=1 → 过去");

        // 重复 id
        let dup: FactHandle = Rc::new(ActionResolvedFact::new(
            FactId::new_id(1, 0, 0),
            1,
            CauseRef::NONE,
            4,
            1,
            "op",
            true,
            None,
        ));
        assert!(w.append(dup).is_err());

        // 因果断裂
        let broken: FactHandle = Rc::new(ActionResolvedFact::new(
            FactId::new_id(1, 1, 3),
            1,
            CauseRef::from_fact(FactId { value: 0xDEAD }),
            5,
            1,
            "op",
            true,
            None,
        ));
        assert!(matches!(w.append(broken), Err(SimError::Causality(_))));
    }

    #[test]
    fn view_derives_relations_and_fields_and_hash_changes() {
        let mut w = SimWorld::new(1);
        let fid = w.next_fact_id();
        w.append(Rc::new(RelationChangedFact {
            id: fid,
            at: 0,
            cause: CauseRef::NONE,
            key: RelationKey::new(1, 2),
            prev: None,
            new: "hostile".to_string(),
        }))
        .unwrap();
        let fid = w.next_fact_id();
        w.append(Rc::new(AgentSelfStateChangedFact {
            id: fid,
            at: 0,
            cause: CauseRef::NONE,
            subject: 1,
            field: "plan".to_string(),
            value: PayloadRef::empty("plan.v1"),
        }))
        .unwrap();

        let view = w.view();
        assert_eq!(view.relation(1, 2).unwrap().kind, "hostile");
        assert_eq!(view.relation(2, 1).unwrap().kind, "hostile", "关系对称");
        assert!(view.agent_field(1, "plan").is_some());
        assert!(view.agent_field(1, "nope").is_none());
        let h1 = view.compute_hash();

        // 新 tick 新事实 → 哈希必变(变更留痕:主体字段必须参与哈希)
        w.advance();
        let fid = w.next_fact_id();
        w.append(Rc::new(AgentSelfStateChangedFact {
            id: fid,
            at: 1,
            cause: CauseRef::NONE,
            subject: 1,
            field: "plan2".to_string(),
            value: PayloadRef::empty("plan.v1"),
        }))
        .unwrap();
        let view2 = w.view();
        assert_ne!(view2.compute_hash(), h1);
    }

    #[test]
    fn council_freeze_and_advance() {
        let mut w = SimWorld::new(1);
        let frozen = w.snapshot_for_council();
        assert!(w.is_council_frozen());
        // 冻结期间 view 恒为快照
        assert_eq!(w.view().at, frozen.at);
        w.end_council();
        assert!(!w.is_council_frozen());
        w.advance();
        assert_eq!(w.current_tick(), 1);
    }
}

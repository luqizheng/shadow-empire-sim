//! `DecisionCaches.cs` 移植 —— 决策缓存与目标画像缓存。
//!
//! 两个缓存的定位完全不同:
//!   * `DecisionCache`      —— 跨 tick 复用「同一情境下的同一决策」,省 LLM 调用
//!   * `TargetProfileCache` —— 单次战略决策内复用「目标画像」,省 prompt 组装
//!
//! 关键不变量:
//!   1. 两者都是**派生数据**,丢了不影响真相(可从世界史重建)。
//!   2. 缓存键必须含 worldSeed —— 防止跨存档污染。
//!   3. 目标画像缓存是**一次性**的:跨 tick 丢弃(D8)。
//!   4. 缓存不参与可复现性判定 —— 命中与未命中必须产出**相同**结果。

use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;

use crate::decision::action_submitter::ResolvedAction;
use crate::error::SimError;
use crate::events::envelope::PayloadRef;
use crate::world::sim_world::WorldView;

// ==================================================================
// 决策缓存
// ==================================================================

/// 决策缓存键(内容寻址)。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub struct DecisionCacheKey {
    pub agent_id: i32,
    pub tick: i32,
    /// 世界投影哈希。
    pub view_hash: u64,
    /// prompt 内容哈希。
    pub prompt_hash: u64,
}

impl std::fmt::Display for DecisionCacheKey {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        write!(
            f,
            "agent={} tick={} view=0x{:016X} prompt=0x{:016X}",
            self.agent_id, self.tick, self.view_hash, self.prompt_hash
        )
    }
}

/// 决策缓存接缝(ADR-0010 D9)。
pub trait DecisionCache {
    /// 命中返回 `Some`。
    fn try_get(&self, key: &DecisionCacheKey) -> Option<Vec<ResolvedAction>>;

    /// 写入(重复写覆盖 —— 同键结果必然相同,不构成不一致)。
    fn put(&self, key: DecisionCacheKey, actions: Vec<ResolvedAction>);
}

/// 不缓存 —— 每次都重新决策(最安全,回放最可信)。
#[derive(Debug, Clone, Copy, Default)]
pub struct NullDecisionCache;

impl DecisionCache for NullDecisionCache {
    fn try_get(&self, _key: &DecisionCacheKey) -> Option<Vec<ResolvedAction>> {
        None
    }

    fn put(&self, _key: DecisionCacheKey, _actions: Vec<ResolvedAction>) {}
}

/// 进程内决策缓存。
///
/// **不变量:命中与未命中必须产出相同结果**。因为
/// `Temperature=0 + Seed=WorldSeed` 时,同键的 LLM 决策必然相同。
/// 若调用方改了这两项,缓存就会撒谎 —— 所以键里必须含 `PromptHash`,
/// 且 `Seed` 由引擎从 `WorldSeed` 派生(不可覆盖)。
pub struct InMemoryDecisionCache {
    map: RefCell<HashMap<DecisionCacheKey, Vec<ResolvedAction>>>,
    max_entries: usize,
    /// 命中次数(诊断用)。
    pub hit_count: std::cell::Cell<i32>,
    /// 未命中次数(诊断用)。
    pub miss_count: std::cell::Cell<i32>,
}

impl InMemoryDecisionCache {
    /// # Errors
    /// `max_entries <= 0`。
    pub fn new(max_entries: i32) -> Result<Self, SimError> {
        if max_entries <= 0 {
            return Err(SimError::Configuration(format!(
                "InMemoryDecisionCache maxEntries must be positive, got {max_entries}"
            )));
        }
        Ok(InMemoryDecisionCache {
            map: RefCell::new(HashMap::new()),
            max_entries: max_entries as usize,
            hit_count: std::cell::Cell::new(0),
            miss_count: std::cell::Cell::new(0),
        })
    }

    #[must_use]
    pub fn count(&self) -> usize {
        self.map.borrow().len()
    }

    /// 丢弃全部缓存与计数。
    pub fn clear(&self) {
        self.map.borrow_mut().clear();
        self.hit_count.set(0);
        self.miss_count.set(0);
    }
}

impl DecisionCache for InMemoryDecisionCache {
    fn try_get(&self, key: &DecisionCacheKey) -> Option<Vec<ResolvedAction>> {
        if let Some(actions) = self.map.borrow().get(key) {
            self.hit_count.set(self.hit_count.get() + 1);
            return Some(actions.clone());
        }
        self.miss_count.set(self.miss_count.get() + 1);
        None
    }

    fn put(&self, key: DecisionCacheKey, actions: Vec<ResolvedAction>) {
        let mut map = self.map.borrow_mut();
        // 简单容量控制:满了就清空(LRU 需要访问序,收益不抵复杂度)
        if map.len() >= self.max_entries {
            map.clear();
        }
        map.insert(key, actions);
    }
}

/// 决策缓存键构造器(FNV-1a 64)。
pub struct DecisionCacheKeys;

impl DecisionCacheKeys {
    /// 构造决策缓存键。`world_seed` 混入 promptHash ——
    /// 同一 prompt 在不同存档里是不同决策。
    #[must_use]
    pub fn build(
        world_seed: i32,
        agent_id: i32,
        tick: i32,
        view_hash: u64,
        system_prompt: Option<&str>,
        user_prompt: Option<&str>,
    ) -> DecisionCacheKey {
        let mut h = fnv1a64_seed(world_seed as u32 as u64, system_prompt);
        h = fnv1a64_continue(h, user_prompt);
        DecisionCacheKey {
            agent_id,
            tick,
            view_hash,
            prompt_hash: h,
        }
    }
}

/// FNV-1a 64:种子为 0 时用标准偏移量;随后按 **char(UTF-32 码元)** 混入
/// —— 与 C# `for (i..s.Length) h ^= s[i]` 逐位一致(C# 的 char 是 UTF-16
/// 码元;对 BMP 字符等价,增补平面字符 C# 拆两个代理,Rust 用 UTF-16 编码
/// 复刻同一行为)。
fn fnv1a64_seed(seed: u64, s: Option<&str>) -> u64 {
    let Some(s) = s else { return seed };
    let mut h = if seed == 0 {
        14_695_981_039_346_656_037
    } else {
        seed
    };
    for unit in s.encode_utf16() {
        h ^= u64::from(unit);
        h = h.wrapping_mul(1_099_511_628_211);
    }
    h
}

fn fnv1a64_continue(h: u64, s: Option<&str>) -> u64 {
    fnv1a64_seed(h, s)
}

// ==================================================================
// 目标画像缓存
// ==================================================================

/// 目标画像 —— 主体对某个目标的**认知摘要**(LLM prompt 的原料)。
///
/// 构造公开,因为**调用方**要造它(引擎不知道画像由什么字段构成)。
/// `source_view_hash` 由缓存填写,构造者不用管。
#[derive(Debug, Clone, Default)]
pub struct TargetProfile {
    pub target_id: i32,
    /// 主体对该目标的关系标签(来自 RelationChangedFact)。
    pub relation: Option<String>,
    /// 已知的势力字段(路径 → PayloadRef),由调用方提供。
    pub fields: HashMap<String, PayloadRef>,
    /// 最近互动摘要(自由文本,由调用方渲染)。
    pub recent_history: Option<String>,
    /// 画像构造时的世界哈希 —— 世界变了画像即失效。由缓存填写。
    pub source_view_hash: u64,
}

/// 目标画像提供者(接缝)。
///
/// 引擎不知道"画像"由什么字段构成 —— 调用方按自己的游戏语义提供。
pub trait TargetProfileProvider {
    /// 为 (观察者, 目标) 构造画像;无信息返回 `None`。
    fn build(&self, observer_id: i32, target_id: i32, view: &WorldView) -> Option<TargetProfile>;
}

/// 目标画像缓存(ADR-0010 D8)—— **一次性**。
///
/// 为什么一次性:跨 tick 复用画像 = LLM 拿着过期认知决策 =
/// "AI 记得三年前的事"。画像是**派生数据**,可从世界史重建;
/// LLM 决策本就低频(每 N tick),重建成本可接受。
///
/// 失效条件:世界哈希变化(任何事实追加)→ 整个缓存作废。
/// 这比"按 tick 失效"更严 —— 同一 tick 内若主体间的决策落地了事实,
/// 后续主体也不该看到过期画像(否则主体间互相偷看)。
pub struct DisposableTargetProfileCache {
    inner: Rc<dyn TargetProfileProvider>,
    view: Rc<WorldView>,
    view_hash: u64,
    map: RefCell<HashMap<i64, TargetProfile>>,
    /// 已构造的画像数(含重复请求)。
    pub build_count: std::cell::Cell<i32>,
    /// 缓存命中数。
    pub hit_count: std::cell::Cell<i32>,
}

impl DisposableTargetProfileCache {
    pub fn new(inner: Rc<dyn TargetProfileProvider>, view: Rc<WorldView>) -> Self {
        let view_hash = view.compute_hash();
        DisposableTargetProfileCache {
            inner,
            view,
            view_hash,
            map: RefCell::new(HashMap::new()),
            build_count: std::cell::Cell::new(0),
            hit_count: std::cell::Cell::new(0),
        }
    }

    /// 丢弃全部画像(朝会结束 / 战略决策完成时调用)。
    pub fn dispose(&self) {
        self.map.borrow_mut().clear();
    }
}

impl TargetProfileProvider for DisposableTargetProfileCache {
    fn build(&self, observer_id: i32, target_id: i32, view: &WorldView) -> Option<TargetProfile> {
        // 世界变了 → 画像作废
        let current_hash = view.compute_hash();
        if current_hash != self.view_hash {
            // C# 抛 SimConfigurationException —— 一次性契约被破坏是装配错误
            panic!(
                "World changed while using DisposableTargetProfileCache — \
                 a fresh cache is required per decision (see ADR-0010 D8)."
            );
        }

        let key = ((observer_id as u32 as i64) << 32) | (target_id as u32 as i64);
        if let Some(cached) = self.map.borrow().get(&key) {
            self.hit_count.set(self.hit_count.get() + 1);
            return Some(cached.clone());
        }

        self.build_count.set(self.build_count.get() + 1);
        let mut profile = self.inner.build(observer_id, target_id, &self.view)?;
        profile.source_view_hash = current_hash;
        self.map.borrow_mut().insert(key, profile.clone());
        Some(profile)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    // 移植自语义:InMemoryDecisionCache 命中/未命中/容量清空
    #[test]
    fn in_memory_cache_hit_miss_and_capacity() {
        let cache = InMemoryDecisionCache::new(2).unwrap();
        let k1 = DecisionCacheKey {
            agent_id: 1,
            tick: 1,
            view_hash: 0xA,
            prompt_hash: 0xB,
        };
        assert!(cache.try_get(&k1).is_none());
        assert_eq!(cache.miss_count.get(), 1);

        cache.put(
            k1,
            vec![ResolvedAction {
                action_id: 7,
                ..Default::default()
            }],
        );
        let hit = cache.try_get(&k1).unwrap();
        assert_eq!(hit[0].action_id, 7);
        assert_eq!(cache.hit_count.get(), 1);

        // 满了清空
        let k2 = DecisionCacheKey {
            agent_id: 2,
            tick: 1,
            view_hash: 0xA,
            prompt_hash: 0xB,
        };
        let k3 = DecisionCacheKey {
            agent_id: 3,
            tick: 1,
            view_hash: 0xA,
            prompt_hash: 0xB,
        };
        cache.put(k2, vec![]);
        cache.put(k3, vec![]);
        assert_eq!(cache.count(), 1, "容量 2:第三次 put 触发清空后只剩最后一条");
    }

    #[test]
    fn cache_key_mixes_seed_and_prompts() {
        let a = DecisionCacheKeys::build(42, 1, 1, 0xFF, Some("sys"), Some("usr"));
        let b = DecisionCacheKeys::build(43, 1, 1, 0xFF, Some("sys"), Some("usr"));
        assert_ne!(a, b, "不同存档同 prompt 必不同键");

        let c = DecisionCacheKeys::build(42, 1, 1, 0xFF, Some("sys"), Some("usr2"));
        assert_ne!(a, c, "user prompt 不同 → 键不同");

        let d = DecisionCacheKeys::build(42, 1, 1, 0xFF, None, None);
        let e = DecisionCacheKeys::build(42, 1, 1, 0xFF, None, None);
        assert_eq!(d, e, "null prompt 两次构造一致(C# Fnv1a64 null → 原样返回)");
    }

    #[test]
    fn zero_max_entries_rejected() {
        assert!(InMemoryDecisionCache::new(0).is_err());
        assert!(InMemoryDecisionCache::new(-1).is_err());
    }
}

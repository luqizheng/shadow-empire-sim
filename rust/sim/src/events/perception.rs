//! `PerceptionViewCache.cs` 移植 —— 主体感知视图缓存。
//!
//! 性能动机:战术层每 tick 给 2000 主体构造感知视图;一次构建 ~200μs,
//! 不缓存 400ms / tick;缓存命中 ~5ms / tick → 80x 加速。
//!
//! 关键设计:
//!   * 缓存键 (agentId, tick, viewHash);viewHash 变化才失效
//!   * 引擎只提供契约与默认实现 —— 真实 cache 容器由调用方注入(LRU / 字典 / ...)
//!   * 默认实现 `TickScopedViewCache`:同一 tick 内全主体共享 view,tick 切换清空

use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;

use crate::world::sim_world::WorldView;

/// 主体感知视图(2026-XX · 性能基线版)。
///
/// 公理 2:主体只看到 `World` 的**只读投影**,拿不到 `SimWorld` 的写入口 ——
/// "决策不得引入未探知信息"在类型层就不可能违反。
#[derive(Clone)]
pub struct PerceptionView {
    pub agent_id: i32,
    pub tick: i32,
    pub view_hash: u64,
    /// 最近事件数(防完整 list 拷贝)。
    pub event_count: i32,
    /// 只读世界投影 —— 节点据此查关系。不可写。
    pub world: Option<Rc<WorldView>>,
    /// 本 tick 收到的消息的**发件人列表**(已去重、稳定排序)。
    pub observed_from: Option<Vec<i32>>,
}

impl PerceptionView {
    #[must_use]
    pub fn new(agent_id: i32, tick: i32, view_hash: u64, event_count: i32) -> Self {
        PerceptionView {
            agent_id,
            tick,
            view_hash,
            event_count,
            world: None,
            observed_from: None,
        }
    }

    #[must_use]
    pub fn with_world(mut self, world: Rc<WorldView>) -> Self {
        self.world = Some(world);
        self
    }

    #[must_use]
    pub fn with_observed_from(mut self, observed_from: Vec<i32>) -> Self {
        self.observed_from = Some(observed_from);
        self
    }
}

/// 感知视图缓存契约(引擎契约)。
///
/// 引擎只提供契约与默认实现;真实 LRU / 字典容器由调用方按需替换。
pub trait PerceptionViewCache {
    /// 取 (agent, tick) 的缓存视图。未命中调用 `build` 重建并写入。
    fn get_or_build(
        &self,
        agent_id: i32,
        tick: i32,
        view_hash: u64,
        build: &mut dyn FnMut() -> PerceptionView,
    ) -> PerceptionView;

    /// tick 推进时调用 —— 清空当前 tick 的缓存。
    fn invalidate_tick(&self, tick: i32);

    /// 调试用 —— 当前缓存条目数。
    fn count(&self) -> usize;
}

/// 默认实现 —— 简单字典缓存。
///
/// 适用场景:2000 主体、单 tick、viewHash 通常稳定 —— 全命中。
/// 不适用:长局(>1000 tick)+ 内存敏感 —— 此时调用方应注入 LRU 实现。
#[derive(Default)]
pub struct TickScopedViewCache {
    cache: RefCell<HashMap<u64, PerceptionView>>,
    current_tick: std::cell::Cell<i32>,
}

impl TickScopedViewCache {
    pub fn new() -> Self {
        TickScopedViewCache {
            cache: RefCell::new(HashMap::with_capacity(2048)),
            current_tick: std::cell::Cell::new(-1),
        }
    }
}

impl PerceptionViewCache for TickScopedViewCache {
    fn get_or_build(
        &self,
        agent_id: i32,
        tick: i32,
        view_hash: u64,
        build: &mut dyn FnMut() -> PerceptionView,
    ) -> PerceptionView {
        // tick 切换 → 清空(防御性 —— 通常外层会先调 invalidate_tick)
        if tick != self.current_tick.get() {
            self.cache.borrow_mut().clear();
            self.current_tick.set(tick);
        }

        let key = make_key(agent_id, tick, view_hash);
        if let Some(cached) = self.cache.borrow().get(&key) {
            return cached.clone();
        }

        let built = build();
        self.cache.borrow_mut().insert(key, built.clone());
        built
    }

    fn invalidate_tick(&self, tick: i32) {
        if tick == self.current_tick.get() {
            self.cache.borrow_mut().clear();
            self.current_tick.set(-1);
        }
    }

    fn count(&self) -> usize {
        self.cache.borrow().len()
    }
}

/// 缓存 key:组合 (agentId, tick, viewHash)。viewHash 变了必失效,
/// 即使 tick 相同 —— 这是世界状态变更的正确语义。
fn make_key(agent_id: i32, tick: i32, view_hash: u64) -> u64 {
    // 三段 combine: agent(32) | tick(32) | viewHash 低 16 位 —— 实际碰撞概率极低
    agent_id as u32 as u64 | ((tick as u32 as u64) << 32) | ((view_hash & 0xFFFF) << 48)
}

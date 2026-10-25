//! `IAgentRegistry.cs` 移植 —— 主体注册表。
//!
//! 关键设计:
//!   * 装配期一次性校验 `llm_capable()==true` 数量 ≤ MaxLlmCapableAgents
//!   * 运行时提供 `llm_candidates()` —— 战略 tick 直接遍历
//!   * 稳定排序:`llm_candidates()` 按 (AgentId asc) 返回(硬约束 6)
//!   * 注册表是 readonly —— 装配后不可改(避免 LlmCapable 在 tick 中漂移)

use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;

use crate::decision::agent::{AgentHandle, SimLoopConfig};
use crate::error::SimError;

/// 主体注册表(2026-XX · 性能基线版)。
///
/// 引擎只观察主体的 id 与 LLM 资格;具体内容由调用方实现决定。
///
/// **装配期校验**:构造时静态校验 `llm_capable()==true` 且非玩家的主体数
/// ≤ `config.max_llm_capable_agents()`;超出报错。这是防止调用方误把 500 个
/// 主体标 LLM 可用导致单 tick LLM 调用 = 1000+ 的护栏。
pub struct AgentRegistry {
    by_id: HashMap<i32, AgentHandle>,
    all_ids: Vec<i32>,
    llm_capable: Vec<AgentHandle>,
}

impl AgentRegistry {
    /// # Errors
    /// 重复 id / LLM 候选超上限(`SimError::Configuration`)。
    pub fn new(agents: Vec<AgentHandle>, config: &dyn SimLoopConfig) -> Result<Self, SimError> {
        let mut by_id: HashMap<i32, AgentHandle> = HashMap::new();
        let mut llm_capable: Vec<AgentHandle> = Vec::new();

        for a in agents {
            let id = a.borrow().id();
            if by_id.contains_key(&id) {
                return Err(SimError::Configuration(format!(
                    "Duplicate agent id {id} in registry"
                )));
            }

            // 提取 LLM 候选(通过 llm_capable 面)
            let (capable, player) = {
                let agent = a.borrow();
                (agent.llm_capable(), agent.is_player())
            };
            // 玩家不能进 LLM 候选 —— 玩家决策由人类驱动
            if capable && !player {
                llm_capable.push(Rc::clone(&a));
            }

            by_id.insert(id, a);
        }

        // 性能护栏:硬上限校验
        if llm_capable.len() as i64 > i64::from(config.max_llm_capable_agents()) {
            return Err(SimError::Configuration(format!(
                "Too many LLM-capable agents: {} > {}. \
                 Reduce LlmCapable=true subjects or raise MaxLlmCapableAgents.",
                llm_capable.len(),
                config.max_llm_capable_agents()
            )));
        }

        // 稳定排序:按 AgentId asc
        llm_capable.sort_by_key(|a| a.borrow().id());
        let mut all_ids: Vec<i32> = by_id.keys().copied().collect();
        all_ids.sort_unstable();

        Ok(AgentRegistry {
            by_id,
            all_ids,
            llm_capable,
        })
    }

    /// 所有主体的稳定序列 (id asc)。
    #[must_use]
    pub fn all(&self) -> Vec<AgentHandle> {
        self.all_ids
            .iter()
            .filter_map(|id| self.by_id.get(id).cloned())
            .collect()
    }

    /// LLM 候选主体 (llm_capable=true 且非玩家),已按 id 排序。
    /// 战略层并行调度直接遍历本集合 —— 性能基线 2000→~20。
    #[must_use]
    pub fn llm_candidates(&self) -> &[AgentHandle] {
        &self.llm_capable
    }

    /// 取指定 id 的主体;不存在返回 `None`。
    #[must_use]
    pub fn get(&self, agent_id: i32) -> Option<AgentHandle> {
        self.by_id.get(&agent_id).cloned()
    }

    #[must_use]
    pub fn count(&self) -> usize {
        self.by_id.len()
    }

    #[must_use]
    pub fn llm_capable_count(&self) -> usize {
        self.llm_capable.len()
    }
}

/// `Shared<AgentRegistry>` 句柄(SimLoop 持有;注册表装配后只读)。
pub type SharedAgentRegistry = Rc<RefCell<AgentRegistry>>;

#[cfg(test)]
mod tests {
    use super::*;
    use crate::decision::agent::{Agent, BehaviorCatalog, PerceptionEvent};
    use crate::rng::SimRng;

    struct StubAgent {
        id: i32,
        llm: bool,
        player: bool,
        rng: SimRng,
        catalog: BehaviorCatalog,
    }
    impl StubAgent {
        fn stub(id: i32, llm: bool, player: bool) -> AgentHandle {
            Rc::new(RefCell::new(StubAgent {
                id,
                llm,
                player,
                rng: SimRng::new(42, Some(&format!("agent.{id}.test"))),
                catalog: BehaviorCatalog::default(),
            }))
        }
    }
    impl Agent for StubAgent {
        fn id(&self) -> i32 {
            self.id
        }
        fn catalog(&self) -> &BehaviorCatalog {
            &self.catalog
        }
        fn rng_stream(&self) -> &SimRng {
            &self.rng
        }
        fn on_perception(&mut self, _evt: &PerceptionEvent) {}
        fn tick_intent(&mut self, _tick: i32) {}
        fn llm_capable(&self) -> bool {
            self.llm
        }
        fn is_player(&self) -> bool {
            self.player
        }
    }

    fn config(max: i32) -> crate::decision::agent::DefaultSimLoopConfig {
        crate::decision::agent::DefaultSimLoopConfig {
            max_llm_capable_agents: max,
            strategic_interval_ticks: 7,
        }
    }

    #[test]
    fn registers_sorted_and_filters_players() {
        let registry = AgentRegistry::new(
            vec![
                StubAgent::stub(3, true, false),
                StubAgent::stub(1, false, false),
                StubAgent::stub(2, true, true), // 玩家 LLM → 排除
            ],
            &config(50),
        )
        .unwrap();

        let ids: Vec<i32> = registry.all().iter().map(|a| a.borrow().id()).collect();
        assert_eq!(ids, vec![1, 2, 3], "All() 按 id 升序");
        assert_eq!(registry.count(), 3);

        let llm_ids: Vec<i32> = registry
            .llm_candidates()
            .iter()
            .map(|a| a.borrow().id())
            .collect();
        assert_eq!(llm_ids, vec![3], "玩家不进 LLM 候选");
        assert_eq!(registry.llm_capable_count(), 1);
    }

    #[test]
    fn duplicate_id_rejected() {
        assert!(AgentRegistry::new(
            vec![
                StubAgent::stub(1, false, false),
                StubAgent::stub(1, false, false)
            ],
            &config(50),
        )
        .is_err());
    }

    #[test]
    fn llm_cap_over_limit_rejected() {
        let agents: Vec<AgentHandle> = (1..=3).map(|i| StubAgent::stub(i, true, false)).collect();
        match AgentRegistry::new(agents, &config(2)) {
            Err(err) => assert!(err.to_string().contains("Too many LLM-capable agents")),
            Ok(_) => panic!("超上限必须报错"),
        }
    }
}

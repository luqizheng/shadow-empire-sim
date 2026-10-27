//! `SimRngWarmer` 移植 —— PRNG 流预热器。
//!
//! 源文件:`ShadowEmpire.Sim/Core/SimRngWarmer.cs`。
//! 纪律:预热只做派生(FNV-1a + splitmix32),**不调 `next_raw`,不消耗熵**;
//! 对同一 `(agent_id, stream_name)` 幂等。

use std::collections::HashMap;

use crate::error::SimError;
use crate::rng::derive_seed;

/// 主体标识的最小面。
///
/// C# `PrimeAll(IEnumerable<IAgent>)` 只消费 `a.Id`,本模板只把这一面提成
/// trait —— 这正是「C# 接口 → Rust trait」的移植样板:按消费面切最小契约。
/// 后续移植 `IAgent`(Decision 层)时,完整的 `Agent` trait 以本 trait 作
/// supertrait,主体实现无需改动。
pub trait AgentId {
    /// 主体 id(在所属注册表内唯一)。
    fn id(&self) -> i32;
}

/// PRNG 流预热器。装配阶段把所有主体所有 stream 的 sfc32 状态预先派生,
/// 避免 tick 1 的冷启动尖峰。
///
/// 与 C# 的显式差异(rust/PORTING.md 差异表 #4):C# `Prime` 构造 `SimRNG`
/// 后即丢弃 —— 在 Rust 里优化器可以把这种纯计算整个消除;Rust 版把派生出的
/// 4-uint 状态存入内部 map,既是真实的 warm 工作,行为(幂等 / 计数 /
/// 不消耗熵)又与 C# 完全一致。消费接口(`SimRng::from_state`)随
/// Decision 层移植提供。
pub struct SimRngWarmer {
    warmed: HashMap<u64, [u32; 4]>,
    world_seed: i32,
}

impl SimRngWarmer {
    /// C# 抛 `ArgumentException` 的 `worldSeed == int.MinValue`
    /// 在这里变成 `Err`(硬约束 5:越界参数报错,不静默降级)。
    pub fn new(world_seed: i32) -> Result<Self, SimError> {
        if world_seed == i32::MIN {
            return Err(SimError::InvalidArgument(
                "worldSeed cannot be int.MinValue".to_string(),
            ));
        }
        Ok(SimRngWarmer {
            warmed: HashMap::new(),
            world_seed,
        })
    }

    /// 预热一条主体流。返回 `true` = 本次实际预热;`false` = 已预热(幂等)。
    pub fn prime(&mut self, agent_id: i32, stream_name: &str) -> bool {
        let key = make_key(agent_id, stream_name);
        if self.warmed.contains_key(&key) {
            return false;
        }
        let name = agent_stream_name(agent_id, stream_name);
        // 预热 = 派生 4-uint 状态并缓存。不调 next_raw —— 不消耗熵,
        // 与 C# 「构造即预热、可观察的全部 warm 工作」对齐。
        self.warmed
            .insert(key, derive_seed(self.world_seed, Some(&name)));
        true
    }

    /// 批量预热:每个主体 × 每个 stream 名。返回实际预热的流数。
    ///
    /// C# 版跳过 null 主体项;Rust 侧引用非空,该分支不可表示,自然消失。
    pub fn prime_all<'a, A>(
        &mut self,
        agents: impl IntoIterator<Item = &'a A>,
        stream_names: &[&str],
    ) -> usize
    where
        A: AgentId + 'a,
    {
        let mut count = 0;
        for agent in agents {
            for name in stream_names {
                if self.prime(agent.id(), name) {
                    count += 1;
                }
            }
        }
        count
    }

    /// 已预热的流数。
    #[must_use]
    pub fn warmed_count(&self) -> usize {
        self.warmed.len()
    }

    /// 取一条预热好的流(`SimRng::from_state` 消费)。
    /// 未预热返回 `None` —— 调用方走 `SimRng::new` 冷路径并自行 `prime`。
    #[must_use]
    pub fn warmed_state(&self, agent_id: i32, stream_name: &str) -> Option<[u32; 4]> {
        self.warmed.get(&make_key(agent_id, stream_name)).copied()
    }
}

/// warmer 内部去重键:FNV-1a over `(agentId 低半字 | agentId 高半字 | stream_name)`。
///
/// 与 SimRng 自身的种子派生**无关**,仅用于去重;逐位对拍值由 golden 文件锁死
/// (C# 侧 `MakeKey` 是 private,verify/ParityDump 经反射读取)。
#[must_use]
pub fn make_key(agent_id: i32, stream_name: &str) -> u64 {
    const FNV_OFFSET: u32 = 2_166_136_261;
    const FNV_PRIME: u32 = 16_777_619;

    let mut h = FNV_OFFSET;
    h = (h ^ (agent_id as u32)).wrapping_mul(FNV_PRIME);
    h = (h ^ ((agent_id >> 16) as u32)).wrapping_mul(FNV_PRIME);
    for byte in stream_name.as_bytes() {
        h = (h ^ u32::from(*byte)).wrapping_mul(FNV_PRIME);
    }
    u64::from(h)
}

/// 与 SimRNG 现有约定一致:流名 = `agent.<id>.<streamName>`(ADR-0005)。
fn agent_stream_name(agent_id: i32, stream_name: &str) -> String {
    format!("agent.{agent_id}.{stream_name}")
}

#[cfg(test)]
mod tests {
    use super::*;

    struct StubAgent(i32);
    impl AgentId for StubAgent {
        fn id(&self) -> i32 {
            self.0
        }
    }

    // 移植自 TestPerformancePrimitives.SimRngWarmer_IsIdempotent
    #[test]
    fn prime_is_idempotent() {
        let mut warmer = SimRngWarmer::new(42).unwrap();
        assert!(warmer.prime(1, "decision-tactical"));
        assert!(!warmer.prime(1, "decision-tactical")); // 重复 warm
        assert_eq!(warmer.warmed_count(), 1);
    }

    #[test]
    fn min_seed_is_rejected_not_silently_accepted() {
        assert!(SimRngWarmer::new(i32::MIN).is_err());
    }

    #[test]
    fn prime_all_counts_fresh_streams_only() {
        let mut warmer = SimRngWarmer::new(7).unwrap();
        let agents = [StubAgent(1), StubAgent(2)];
        let streams = ["decision-tactical", "perception"];
        assert_eq!(warmer.prime_all(&agents, &streams), 4);
        assert_eq!(warmer.prime_all(&agents, &streams), 0); // 幂等
        assert_eq!(warmer.warmed_count(), 4);
    }

    #[test]
    fn warmed_state_restores_identical_stream() {
        // 消费接口闭环:warm 出的状态还原的流 ≡ 直接构造的流(逐位一致)
        let mut warmer = SimRngWarmer::new(42).unwrap();
        warmer.prime(7, "decision-tactical");
        let state = warmer.warmed_state(7, "decision-tactical").expect("已预热");
        let mut via_warm = crate::rng::SimRng::from_state(state);
        let mut via_new = crate::rng::SimRng::new(42, Some("agent.7.decision-tactical"));
        for _ in 0..100 {
            // 公共 API 比较(位型一致 ⇒ 序列一致)
            assert_eq!(
                via_warm.next_float(-1.0, 1.0).to_bits(),
                via_new.next_float(-1.0, 1.0).to_bits()
            );
            assert_eq!(via_warm.next_int(0, 1000), via_new.next_int(0, 1000));
        }
        assert!(warmer.warmed_state(7, "other").is_none());
    }

    #[test]
    fn keys_distinguish_agent_and_name() {
        assert_ne!(
            make_key(1, "decision-tactical"),
            make_key(2, "decision-tactical")
        );
        assert_ne!(make_key(-5, "域"), make_key(5, "域"));
        assert_eq!(make_key(0, ""), 0x0000_0000_1176_97CD); // golden w 段(0 / 空名)
    }
}

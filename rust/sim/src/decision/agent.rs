//! `IAgent.cs` / `LlmCapableAgent.cs` 移植 —— 主体契约与 LLM 能力可选面。
//!
//! 主体契约在 2026-XX 评审后已收口为最小集(Id / Catalog / RngStream /
//! OnPerception / TickIntent);"是什么层、要不要 hawk/dove"全部由调用方
//! 自行决定。
//!
//! 可选接口的 Rust 映射(差异表 #9):C# 的 `ITickAwareAgent` /
//! `ILlmCapableAgent` 是"可选实现 + `as` 转型探测";Rust 折成本 trait 的
//! **无操作默认方法** —— 实现者覆写即"实现可选接口",不覆写即行为不变
//! (非实现者调 OnTick 本就无事发生)。

use crate::error::Shared;
use crate::events::delivery::Message;
use crate::events::pending::OccurredEvent;
use crate::rng::SimRng;

/// 行为目录(2026-XX 简化)。引擎侧只观察条目数量,不消费条目内容
/// (具体条目属调用方实现)。
#[derive(Debug, Default, Clone)]
pub struct BehaviorCatalog {
    count: i32,
}

impl BehaviorCatalog {
    pub fn add(&mut self) {
        self.count += 1;
    }

    #[must_use]
    pub fn count(&self) -> i32 {
        self.count
    }
}

/// 感知事件 = 一次投递抵达主体(ADR-0006 D1 + ADR-0005 D1 的接口落点)。
///
/// 纪律(agents/constraints.md §四.5 #8):主体感知**只能**来自 MessageBus
/// 的投递。`message` 为 `None` 表示"非投递来源的内部触发",属例外情形,
/// 引擎侧不得以它作为读取世界真相的入口。
///
/// 与 C# 的差异:`payload` 在 C# 是 `object`(约定为 OccurredEvent);
/// Rust 直接给类型化引用。
pub struct PerceptionEvent<'a> {
    pub tick: i32,
    /// 投递内容(本 tick 落地的源事件;未发布过 = None)。
    pub payload: Option<&'a OccurredEvent>,
    /// 本次投递副本(eventId / tArrive / fidelity / channel)。None = 非投递来源。
    pub message: Option<&'a Message>,
}

/// 主体契约(ADR-0005 v0.38.x 简化)。引擎感知主体所需的最小面。
pub trait Agent {
    /// 主体 id(在所属注册表内唯一)。
    fn id(&self) -> i32;

    /// 行为目录(调用方侧实现)。引擎只观察 Count,不消费具体条目。
    fn catalog(&self) -> &BehaviorCatalog;

    /// 主体专享的 RNG 域流(分域流,承 ADR-0001 D2)。
    /// 构造时由调用方用 `agent.<listenerId>` 命名,同 seed → 同序列 → 可复现。
    fn rng_stream(&self) -> &SimRng;

    /// 感知入口(相位 1 · 投递到达时调用)。
    fn on_perception(&mut self, evt: &PerceptionEvent);

    /// 意图入口(相位 2 · tick 推进时调用)。
    fn tick_intent(&mut self, tick: i32);

    /// 可选 tick 感知(C# `ITickAwareAgent.OnTick`;默认无操作)。
    /// PerceptionDecisionLoop 在 TickIntent 之前调用。
    fn on_tick(&mut self, _tick: i32) {}

    /// 可选 LLM 能力(C# `ILlmCapableAgent.LlmCapable`;默认 false)。
    /// true 才有资格进入战略层 LLM 候选集 —— 永不因 ShouldRunStrategic 而例外。
    fn llm_capable(&self) -> bool {
        false
    }

    /// 该主体是否是玩家。战略层调度排除玩家 —— 玩家决策由 UI / 人类驱动。
    fn is_player(&self) -> bool {
        false
    }
}

/// 共享主体句柄(C# `IAgent` 引用的对应物;主体的感知/意图回调会再入
/// EventEngine,故需共享可变)。
pub type AgentHandle = Shared<dyn Agent>;

/// SimLoop 配置(2026-XX · 性能护栏)。
///
/// 装配阶段硬校验:`max_llm_capable_agents` 是 `llm_capable()==true` 主体
/// 数量的硬上限;超出报错。
pub trait SimLoopConfig {
    /// LLM 候选主体硬上限。默认 50。
    fn max_llm_capable_agents(&self) -> i32;

    /// 战略层触发节奏(每 N tick 一次)。由游戏制作者注入 —— 不写死。
    /// 例:回合制 = ticksPerDay * 7。
    fn strategic_interval_ticks(&self) -> i32;
}

/// 默认 SimLoop 配置。性能护栏的保守默认值 —— 游戏制作者按需替换。
#[derive(Debug, Clone)]
pub struct DefaultSimLoopConfig {
    pub max_llm_capable_agents: i32,
    pub strategic_interval_ticks: i32,
}

impl Default for DefaultSimLoopConfig {
    fn default() -> Self {
        DefaultSimLoopConfig {
            max_llm_capable_agents: 50,
            strategic_interval_ticks: 7,
        }
    }
}

impl SimLoopConfig for DefaultSimLoopConfig {
    fn max_llm_capable_agents(&self) -> i32 {
        self.max_llm_capable_agents
    }

    fn strategic_interval_ticks(&self) -> i32 {
        self.strategic_interval_ticks
    }
}

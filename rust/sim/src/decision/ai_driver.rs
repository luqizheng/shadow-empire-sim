//! `IAiDriver.cs` 移植 —— 决策驱动抽象契约。
//!
//! 关键决策(C# 原文,移植保持):
//!   * **引擎不绑 LLamaSharp NuGet** —— 保持硬约束 1(零反向依赖)
//!   * 引擎只暴露接口契约 `AiDriver` + `LlmCallOptions` 数据形状
//!   * 调用方引用 LLamaSharp 并实现具体驱动
//!
//! async 的处置(差异表 #10):C# `DecideAsync` 的异步只服务战略层 LLM
//! 调用(战术层零 LLM 是 `Task.FromResult`)。Rust 侧零依赖约束下不引
//! async 运行时,战略层接缝改为**同步** `run`(调用方可在自己的线程池里
//! 并行多个战略决策再一次性提交)—— 引擎的可复现语义不受影响
//! (SimLoop 提交动作仍按 agentId 稳定排序)。

use crate::decision::action_submitter::ResolvedAction;
use crate::events::perception::PerceptionView;

/// 战略层 LLM 调用选项(引擎契约)。
///
/// 引擎只声明**数据形状**,不引用任何 vendor SDK。
#[derive(Debug, Clone)]
pub struct LlmCallOptions {
    pub max_tokens: i32,
    /// 回放要求严格 = 0。
    pub temperature: f32,
    /// 派生自 worldSeed。
    pub seed: u32,
    pub stop_sequences: Vec<String>,
}

impl Default for LlmCallOptions {
    fn default() -> Self {
        LlmCallOptions {
            max_tokens: 1024,
            temperature: 0.0,
            seed: 0,
            stop_sequences: vec!["</actions>".to_string()],
        }
    }
}

/// LLM 文本响应(引擎契约)。
#[derive(Debug, Clone, Default)]
pub struct LlmReply {
    pub text: String,
    pub tokens: i32,
}

/// 决策驱动接口(引擎契约)。
///
/// 引擎侧内置实现:`BuiltinAiDriver`(战术层,纯规则,零 LLM)。
/// 战略层 LLM 驱动由调用方实现本 trait(内部用 LLamaSharp / OpenAI / ...
/// 或 Rust 侧的 llama-cpp-2 / Ollama HTTP)。
pub trait AiDriver {
    /// 该驱动所属主体(仅用于日志 / 调试)。
    fn owning_agent_id(&self) -> i32;

    /// 决策 —— 给定主体 + view,返回动作列表。
    /// 战术层实现是纯函数(零 LLM);战略层实现内部发起 LLM 调用。
    fn decide(
        &mut self,
        view: &PerceptionView,
    ) -> Result<Vec<ResolvedAction>, crate::error::SimError>;
}

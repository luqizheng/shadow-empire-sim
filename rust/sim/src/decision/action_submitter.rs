//! `IActionSubmitter.cs` 移植 —— 决策 → 影响动作提交器。
//!
//! 性能动机:战术层 2000 主体平均产 2 动作 = 4000 个 ResolvedAction 入队。
//!
//! 关键设计:
//!   * ActionQueue 是 append-only list,按入队序 seq 排序
//!   * 同一 tick 内 seq 单调递增;tick 切换重置 seq
//!   * 不解析 Action 内容 —— 那是 IImpactResolver 的事

use crate::error::SimError;

/// 决议动作(2026-XX · 引擎契约)。
///
/// **Schema 字符串**:引擎不解析具体动作内容。"order.v1" / "move.v2" /
/// "no_op" 都是字符串 —— 实际翻译由调用方的 `ImpactResolver` 决定。
#[derive(Debug, Clone, Default)]
pub struct ResolvedAction {
    pub action_id: i32,
    pub agent_id: i32,
    /// 同 tick 内入队序。
    pub seq: i32,
    /// "order.v1" / "move.v2" / ...
    pub schema: String,
    /// JSON 或调用方自定义格式(引擎不解析)。
    pub payload: Option<String>,
}

/// 决策系统 → 影响系统的动作提交器契约。
///
/// 决策阶段只**收集**动作;"真改世界"统一在 Impact 阶段做。这是
/// 设计文档 §3.4 "决定 → 影响必须可分离"原则的契约落点。
pub trait ActionSubmitterFace {
    /// 提交单个动作(决策驱动循环中调用)。
    fn submit(&mut self, action: ResolvedAction);

    /// 批量提交 —— 战术层 2000 主体最常用。
    fn submit_range(&mut self, actions: impl IntoIterator<Item = ResolvedAction>);

    /// 当前 tick 已提交的动作数。
    fn count(&self) -> usize;

    /// 取当前 tick 的动作快照(按入队序)—— Impact 阶段使用。
    fn drain_for_impact(&mut self) -> Vec<ResolvedAction>;
}

/// 默认动作提交器(简单 append-only list)。
///
/// 线程模型:决策层通常单线程跑(每个 tick 顺序遍历主体),本类**不持锁**。
/// 如调用方用并行决策,需自己注入同步版本。
///
/// `drain_for_impact`:返回内部 list 的快照并清空;调用方拿到稳定快照,
/// 后续 submit 不影响已取出快照。
#[derive(Default)]
pub struct ActionSubmitter {
    queue: Vec<ResolvedAction>,
    seq: i32,
    current_tick: i32,
}

impl ActionSubmitter {
    pub fn new() -> Self {
        Self::default()
    }

    /// 设置当前 tick —— seq 在 tick 切换时重置。
    ///
    /// # Errors
    /// 不 DrainForImpact 就开新 tick —— 报错(不静默降级)。
    pub fn begin_tick(&mut self, tick: i32) -> Result<(), SimError> {
        if tick == self.current_tick {
            return Ok(());
        }
        if !self.queue.is_empty() {
            return Err(SimError::Configuration(format!(
                "ActionSubmitter.BeginTick({tick}) called with {} unflushed actions",
                self.queue.len()
            )));
        }
        self.current_tick = tick;
        self.seq = 0;
        Ok(())
    }
}

impl ActionSubmitterFace for ActionSubmitter {
    fn submit(&mut self, mut action: ResolvedAction) {
        action.seq = self.seq;
        self.seq += 1;
        self.queue.push(action);
    }

    fn submit_range(&mut self, actions: impl IntoIterator<Item = ResolvedAction>) {
        for mut a in actions {
            a.seq = self.seq;
            self.seq += 1;
            self.queue.push(a);
        }
    }

    fn count(&self) -> usize {
        self.queue.len()
    }

    fn drain_for_impact(&mut self) -> Vec<ResolvedAction> {
        std::mem::take(&mut self.queue)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    // 移植自 TestPerformancePrimitives.ActionSubmitter_SubmitRange_AssignsSequentialSeq
    #[test]
    fn submit_range_assigns_sequential_seq() {
        let mut s = ActionSubmitter::new();
        s.begin_tick(100).unwrap();
        s.submit_range([
            ResolvedAction {
                action_id: 1,
                agent_id: 10,
                ..Default::default()
            },
            ResolvedAction {
                action_id: 2,
                agent_id: 20,
                ..Default::default()
            },
            ResolvedAction {
                action_id: 3,
                agent_id: 30,
                ..Default::default()
            },
        ]);

        assert_eq!(s.count(), 3);
        let snap = s.drain_for_impact();
        assert_eq!(snap[0].seq, 0);
        assert_eq!(snap[1].seq, 1);
        assert_eq!(snap[2].seq, 2);
    }

    // 移植自 ActionSubmitter_DrainForImpact_ClearsQueue
    #[test]
    fn drain_clears_queue() {
        let mut s = ActionSubmitter::new();
        s.begin_tick(100).unwrap();
        s.submit(ResolvedAction {
            action_id: 1,
            ..Default::default()
        });
        assert_eq!(s.count(), 1);

        let drained = s.drain_for_impact();
        assert_eq!(drained.len(), 1);
        assert_eq!(s.count(), 0);
    }

    // 移植自 ActionSubmitter_BeginTick_ResetsSeq
    #[test]
    fn begin_tick_resets_seq() {
        let mut s = ActionSubmitter::new();
        s.begin_tick(100).unwrap();
        s.submit(ResolvedAction {
            action_id: 1,
            ..Default::default()
        });
        s.submit(ResolvedAction {
            action_id: 2,
            ..Default::default()
        });
        s.drain_for_impact();

        s.begin_tick(101).unwrap(); // tick 切换
        s.submit(ResolvedAction {
            action_id: 3,
            ..Default::default()
        });
        let snap = s.drain_for_impact();
        assert_eq!(snap[0].seq, 0); // seq 重置
    }

    // 移植自 ActionSubmitter_BeginTick_WithUnflushedActions_Throws
    #[test]
    fn begin_tick_with_unflushed_actions_is_rejected() {
        let mut s = ActionSubmitter::new();
        s.begin_tick(100).unwrap();
        s.submit(ResolvedAction {
            action_id: 1,
            ..Default::default()
        });

        // 不 DrainForImpact 就开新 tick —— 报错(不静默降级)
        assert!(s.begin_tick(101).is_err());
    }
}

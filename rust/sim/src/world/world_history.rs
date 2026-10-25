//! `WorldHistory.cs` 移植 —— append-only 世界史。
//!
//! ADR-0006 D7 · 投递记录:「入队即写世界史;在途消息是世界史的一个投影
//! (view),不是独立数据结构。」
//!
//! 为什么不能各存一份队列(C# 原文):若队列是独立的可变状态,则"队列里
//! 有什么"不在世界史里 → 重放到第 N tick 时队列状态无法重建 → 同种子
//! 不可复现(破 ADR-0001 D1)+ 因果回溯断裂。
//!
//! append-only 纪律(公理 5):本区只有 `record_*` 写入与 `get_*` 读取,
//! **不得出现 Update/Delete/Clear/Remove**。"已投递"不写成 Message 上的
//! 可变布尔位(那等于 Update),而是**追加**一条台账键,使投递本身也是
//! 世界史事实。

use std::collections::{BTreeMap, HashSet};

use crate::compat::ordinal_cmp;
use crate::error::SimError;
use crate::events::delivery::Message;

/// 因果节点。
#[derive(Debug, Clone)]
pub struct CausalNode {
    pub id: i32,
    pub tick_number: i32,
    pub event_type: String,
    pub description: Option<String>,
    pub cause_ids: Vec<i32>,
    /// 状态变化(展示用;BTreeMap = 稳定输出序,显示序与 C# Dictionary
    /// 插入序的差别只影响人读文本,不影响机制)。
    pub state_changes: BTreeMap<String, String>,
}

/// append-only 世界史。
pub struct WorldHistory {
    nodes: Vec<CausalNode>,
    next_id: i32,
    messages: Vec<Message>,
    delivered_keys: HashSet<String>,
}

impl Default for WorldHistory {
    fn default() -> Self {
        Self::new()
    }
}

impl WorldHistory {
    pub fn new() -> Self {
        WorldHistory {
            nodes: Vec::new(),
            next_id: 1,
            messages: Vec::new(),
            delivered_keys: HashSet::new(),
        }
    }

    /// 记录一个事件节点。`cause_ids` / `state_changes` 传 `None` = 空缺省。
    pub fn record_event(
        &mut self,
        tick_number: i32,
        event_type: impl Into<String>,
        description: impl Into<String>,
        cause_ids: Option<Vec<i32>>,
        state_changes: Option<BTreeMap<String, String>>,
    ) -> CausalNode {
        let node = CausalNode {
            id: self.next_id,
            tick_number,
            event_type: event_type.into(),
            description: Some(description.into()),
            cause_ids: cause_ids.unwrap_or_default(),
            state_changes: state_changes.unwrap_or_default(),
        };
        self.next_id += 1;
        self.nodes.push(node.clone());
        node
    }

    /// 全部节点(快照拷贝)。
    #[must_use]
    pub fn get_all_nodes(&self) -> Vec<CausalNode> {
        self.nodes.clone()
    }

    /// 按 id 取节点(借用)。
    #[must_use]
    pub fn get_node(&self, id: i32) -> Option<&CausalNode> {
        self.nodes.iter().find(|n| n.id == id)
    }

    /// 按 tick 取节点(借用,史内顺序)。
    #[must_use]
    pub fn get_nodes_by_tick(&self, tick: i32) -> Vec<&CausalNode> {
        self.nodes
            .iter()
            .filter(|n| n.tick_number == tick)
            .collect()
    }

    // ====================================================================
    // ADR-0006 D7 · 投递记录读写(append-only)
    // ====================================================================

    /// 记录一条新入队的消息(ADR-0006 D1/D7)。入队即入史。
    ///
    /// # Errors
    /// 同 (eventId, listenerId) 重复入队 = 调用方 bug,**报错不静默覆盖**
    /// (`SimError::Configuration`)。
    pub fn record_message(&mut self, message: Message) -> Result<Message, SimError> {
        let key = message.key();
        if self.messages.iter().any(|m| m.key() == key) {
            return Err(SimError::Configuration(format!(
                "重复入队：{key}（同一事件对同一 listener 只应有一条 Message，ADR-0006 D1）"
            )));
        }
        self.messages.push(message.clone());
        Ok(message)
    }

    /// 全部消息(含已投递)。供给在途投影与 UI 回放。
    #[must_use]
    pub fn get_all_messages(&self) -> Vec<Message> {
        self.messages.clone()
    }

    /// **在途消息投影**(ADR-0006 D7):`tOccur ≤ tick < tArrive` ——
    /// "已经发生、但还没送到"。这是"消息在路上"的唯一查询入口。
    /// 它是**投影**,不持有独立队列状态。
    #[must_use]
    pub fn in_flight_messages(&self, tick: i32) -> Vec<Message> {
        self.messages
            .iter()
            .filter(|m| m.is_in_flight_at(tick))
            .cloned()
            .collect()
    }

    /// 已到期但尚未投递的消息(ADR-0006 D7 + D8 稳定序):
    /// `tArrive ≤ tick` 且未在投递台账中。
    ///
    /// 排序 = `(tArrive, listenerId 序数, eventId)`,
    /// **禁止依赖集合插入序**(ADR-0006 D8 · R-13 教训)。
    /// "listenerId 序数"取 UTF-16 序(`StringComparer.Ordinal`),
    /// 使顺序与注册顺序无关 —— 新增/删除一个 listener 不改变其余消息的处理次序。
    #[must_use]
    pub fn due_messages(&self, tick: i32) -> Vec<Message> {
        let mut list: Vec<Message> = self
            .messages
            .iter()
            .filter(|m| m.t_arrive <= tick && !self.delivered_keys.contains(&m.key()))
            .cloned()
            .collect();
        list.sort_by(|a, b| {
            a.t_arrive
                .cmp(&b.t_arrive)
                .then_with(|| ordinal_cmp(&a.listener_id, &b.listener_id))
                .then_with(|| a.event_id.cmp(&b.event_id))
        });
        list
    }

    /// 追记一条投递台账(append-only):某消息已在某 tick 交到某 listener 手上。
    /// 与 `record_message` 配对,构成 D7「队列 = 世界史投影」的完整闭环。
    /// (`tick` 参数在 C# 侧同样未入键 —— 台账键 = eventId:listenerId。)
    pub fn record_message_delivered(&mut self, event_id: i32, listener_id: &str, _tick: i32) {
        self.delivered_keys
            .insert(format!("{event_id}:{listener_id}"));
    }

    /// 投递台账的快照(供复现 / 对账)。
    #[must_use]
    pub fn get_delivered_message_keys(&self) -> HashSet<String> {
        self.delivered_keys.clone()
    }

    #[must_use]
    pub fn is_message_delivered(&self, event_id: i32, listener_id: Option<&str>) -> bool {
        self.delivered_keys
            .contains(&format!("{}:{}", event_id, listener_id.unwrap_or("")))
    }

    /// 因果链的人类可读渲染(递归展开 CauseIds)。
    #[must_use]
    pub fn format_causal_chain(&self, node_id: i32, indent: usize) -> String {
        let Some(node) = self.get_node(node_id) else {
            return String::new();
        };
        let prefix = " ".repeat(indent * 2);
        let mut out = String::new();
        out.push_str(&format!(
            "{prefix}[T{}] {}: {}\n",
            node.tick_number,
            node.event_type,
            node.description.as_deref().unwrap_or("")
        ));
        for (k, v) in &node.state_changes {
            out.push_str(&format!("{prefix}  {k}: {v}\n"));
        }
        for cause_id in &node.cause_ids {
            out.push_str(&self.format_causal_chain(*cause_id, indent + 1));
        }
        out
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::events::delivery::DeliveryChannel;

    fn msg(event_id: i32, listener: &str, t_arrive: i32) -> Message {
        Message {
            event_id,
            listener_id: listener.to_string(),
            t_arrive,
            fidelity: 1.0,
            channel: DeliveryChannel::Direct,
            t_occur: 0,
        }
    }

    #[test]
    fn record_event_assigns_sequential_ids() {
        let mut h = WorldHistory::new();
        let a = h.record_event(1, "A", "a", None, None);
        let b = h.record_event(1, "B", "b", Some(vec![a.id]), None);
        assert_eq!((a.id, b.id), (1, 2));
        assert_eq!(h.get_node(2).unwrap().cause_ids, vec![1]);
    }

    #[test]
    fn duplicate_message_enqueue_is_rejected() {
        // 硬约束 5:重复入队报错不静默覆盖
        let mut h = WorldHistory::new();
        h.record_message(msg(1, "l1", 5)).unwrap();
        assert!(h.record_message(msg(1, "l1", 5)).is_err());
        assert!(
            h.record_message(msg(1, "l2", 5)).is_ok(),
            "不同 listener 各一条"
        );
    }

    #[test]
    fn due_messages_sorted_independent_of_insertion_order() {
        // ADR-0006 D8:多注册一个无关 listener,其余消息的处理次序必须逐位不变
        let mut h = WorldHistory::new();
        h.record_message(msg(3, "charlie", 5)).unwrap();
        h.record_message(msg(1, "alpha", 5)).unwrap();
        h.record_message(msg(2, "bravo", 3)).unwrap();

        let due = h.due_messages(10);
        let keys: Vec<String> = due.iter().map(|m| m.key()).collect();
        assert_eq!(
            keys,
            vec![
                "2:bravo".to_string(),
                "1:alpha".to_string(),
                "3:charlie".to_string()
            ],
            "排序 = (tArrive, listenerId 序数, eventId)"
        );

        // 投递后不再出现
        h.record_message_delivered(2, "bravo", 10);
        let due2 = h.due_messages(10);
        assert!(!due2.iter().any(|m| m.event_id == 2));
    }

    #[test]
    fn in_flight_projection() {
        let mut h = WorldHistory::new();
        h.record_message(msg(1, "l", 5)).unwrap();
        assert!(h.in_flight_messages(3)[0].event_id == 1, "0 ≤ 3 < 5 在途");
        assert!(h.in_flight_messages(5).is_empty(), "5 ≥ tArrive 已到");
    }
}

//! `MessageRouting.cs`(InFlightQueue 部分)移植 —— 收件人裁决与在途队列。
//!
//! 命名留痕(C# 原文):本文件初版定义了收件人裁决契约,但引擎已有
//! `IMessageRouting`(渠道选择契约),两者语义不同(选路 vs 选收件人),
//! 故本契约名 `IRoutePlanner`。
//!
//! 关键不变量:
//!   1. 路由判定权在调用方(IRoutePlanner 必须注入,引擎不提供默认实现)。
//!   2. 重复入队同一 (MessageId, RecipientId) → 报错(不静默)。
//!   3. 取消不删除消息 —— 写一条 MessageCancelledFact 作为新事实。
//!   4. Pull 不删除元素;在途仍是世界史的**投影**,不是独立队列。
//!   5. **投递至多一次**:台账键 = (MessageId, RecipientId)。
//!      记账由 EventRouter.deliver 完成 —— 先记账再交付。
//!   6. 稳定排序:(recipientId asc, arrivesAt asc, messageId asc),
//!      不依赖 Dictionary 顺序。

// 变更留痕(PERF-ROUTING-03-R1):主索引与副本键弃用手工位打包(u64),
// 改为复合键 (i32, i32, MessageId) / (MessageId, i32)。旧打包有三类位宽缺陷:
//   * 副本键 recipient 截到 u16 —— -1 与 65535、1 与 65537 互相碰撞,
//     副本唯一性与投递台账在越界 recipient 下失效;
//   * 主键 arrivesAt 截到 u16 —— 存储位宽不足,≥65536 回绕(65536→0),
//     Pull 的到期过滤跨 65536 tick 失效(未到先达);
//   * MessageId 只保留低位 —— 副本键截低 48 位、主键仅低 16 位:高位不同的
//     两条 id 可能互相碰撞(同 seed、同 seq、同 recipient、tick 相差 65536 的
//     new_id 低 48 位全同,第二条副本被误判"重复入队"直接丢失);主键还因
//     messageId 位段过窄令同桶排序退化为插入序,违反不变量 6(messageId asc)。
// 复合键下 Pull 走 BTreeMap 有界区间查询,只访问 (recipient, arrivesAt ≤ at)
// 的记录,消除旧实现的全索引扫描。

use std::collections::{BTreeMap, HashMap, HashSet};
use std::rc::Rc;

use crate::error::SimError;
use crate::events::envelope::{MessageEnvelope, MessageId, TrustLevel};
use crate::world::sim_world::{SharedSimWorld, WorldView};

/// 路由裁决的一个收件人。
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct RoutedRecipient {
    pub to: i32,
    pub arrives_at: i32,
    pub trust: TrustLevel,
}

/// 收件人裁决接缝(ADR-0009 D4)。**必须注入**。
///
/// 同一条"皇帝驾崩"在慢节奏游戏里可能要 5 tick 才到属地,在实时同步的
/// 游戏里可能即时到达 —— 引擎不替游戏决定。
///
/// 与 `MessageRouting`(渠道选择)的区别:既有契约选**渠道**,本契约选
/// **收件人与到达时间**。两者正交。
pub trait RoutePlanner {
    /// 给定一条待发消息,返回收件人列表(引擎会为每个收件人建副本)。
    fn decide(&self, envelope: &MessageEnvelope, view: &WorldView) -> Vec<RoutedRecipient>;

    /// 给定主体 + 当前 tick,返回本 tick 应投递的消息。
    /// `InFlightQueue` 提供默认实现;调用方可覆盖(如"附庸只收到宗主转发的")。
    fn pull_for(&self, recipient: i32, at: i32, view: &WorldView) -> Vec<Rc<MessageEnvelope>>;
}

/// 在途队列(ADR-0009 D5)—— 世界史的**投影**,不是独立队列。
///
/// 它是什么:一个 (recipientId, arrivesAt) → envelope 的索引。
/// 它不是什么:不是消息的唯一存储 —— 消息本体在 SimWorld 的
/// MessageIssuedFact 里。这里只是加速"某主体在 tick T 收到什么"的查询。
pub struct InFlightQueue {
    // 主索引:按 (recipientId, arrivesAt, messageId) 复合键排序 —— 稳定、可预测。
    // 键天然唯一:同 (MessageId, RecipientId) 的副本在 append 已被拒(键的
    // 第 1、3 分量与之等价)。BTreeMap 的有序性让 Pull 走区间查询而非全扫描。
    by_recipient: BTreeMap<(i32, i32, MessageId), Rc<MessageEnvelope>>,
    // (msgId,to) → envelope。变更留痕(C# 原文):原按 MessageId 去重 →
    // 一条消息投给 N 个收件人时第 2 个就被判重复。正确语义是
    // **(MessageId, RecipientId) 唯一** —— 一条消息对每个收件人各有一份副本。
    // PERF-ROUTING-03-R1:键改为 (MessageId, i32) 元组,不再手工位打包。
    by_copies: HashMap<(MessageId, i32), Rc<MessageEnvelope>>,
    by_message: HashMap<u64, Vec<Rc<MessageEnvelope>>>,
    // 投递台账 —— 键 = (msgId, recipient)。**只在内存**:投递是过程不是
    // 事实,不进 append-only 世界史(与管道 A 的 deliveredKeys 同构)。
    delivered_copies: HashSet<(MessageId, i32)>,
    world: SharedSimWorld,
}

impl InFlightQueue {
    pub fn new(world: SharedSimWorld) -> Self {
        InFlightQueue {
            by_recipient: BTreeMap::new(),
            by_copies: HashMap::new(),
            by_message: HashMap::new(),
            delivered_copies: HashSet::new(),
            world,
        }
    }

    /// 已投递的副本数(一条消息投给 N 人 = 最多 N 条)。
    #[must_use]
    pub fn delivered_copy_count(&self) -> usize {
        self.delivered_copies.len()
    }

    /// 这份副本是否已投递给该收件人(审计 / 复现用)。
    #[must_use]
    pub fn is_copy_delivered(&self, id: MessageId, recipient: i32) -> bool {
        self.delivered_copies.contains(&(id, recipient))
    }

    /// 投递台账的快照(供复现 / 对账)。
    #[must_use]
    pub fn get_delivered_copy_keys(&self) -> HashSet<(MessageId, i32)> {
        self.delivered_copies.clone()
    }

    /// 追记一条投递 —— 幂等,重复记账不报错(同一副本可能被两个调用方各拉一次)。
    ///
    /// 键必须是 **(MessageId, RecipientId)**:`EventRouter.send` 给每个收件人
    /// 建一份独立信封,但它们**共用同一个 MessageId**。只按 MessageId 记账的话,
    /// 一条消息只有 id 最小的收件人拿得到,其余收件人永远收不到。
    pub fn record_delivered(&mut self, envelope: &MessageEnvelope) {
        self.delivered_copies.insert((envelope.id, envelope.to));
    }

    /// 在途副本总数(一条消息投给 N 人 = N 份)。
    #[must_use]
    pub fn count(&self) -> usize {
        self.by_copies.len()
    }

    /// 去重后的消息条数(一条消息投给 N 人 = 1 条)。
    #[must_use]
    pub fn distinct_message_count(&self) -> usize {
        self.by_message.len()
    }

    /// 唯一入队入口。
    ///
    /// # Errors
    /// 同一消息投给同一收件人两次(`SimError::Configuration`)。
    pub fn append(&mut self, envelope: Rc<MessageEnvelope>) -> Result<(), SimError> {
        // 去重键 = (MessageId, RecipientId) —— 元组键,无位打包、无截断碰撞。
        // entry API:一次哈希查找同时完成"查重 + 插入"(PERF-ROUTING-03-R1)。
        // 已取消的消息仍入队(世界史上它"发出过"),但 Pull 时会被过滤。
        let copy_key = (envelope.id, envelope.to);
        match self.by_copies.entry(copy_key) {
            std::collections::hash_map::Entry::Occupied(_) => {
                return Err(SimError::Configuration(format!(
                    "Duplicate message copy in InFlightQueue: {} -> agent {}",
                    envelope.id, envelope.to
                )));
            }
            std::collections::hash_map::Entry::Vacant(slot) => {
                slot.insert(Rc::clone(&envelope));
            }
        }

        self.by_message
            .entry(envelope.id.value)
            .or_default()
            .push(Rc::clone(&envelope));

        // 主索引:键 (to, arrives_at, id) 与去重键等价唯一 → insert 必为新条目
        let key = (envelope.to, envelope.arrives_at, envelope.id);
        let replaced = self.by_recipient.insert(key, envelope);
        debug_assert!(replaced.is_none(), "by_recipient key must be unique");
        Ok(())
    }

    /// 拉取某主体在 tick `at` **尚未投递**的消息(稳定排序)。
    ///
    /// 三重过滤:收件人匹配 → 已到期(ArrivesAt ≤ at) → 既未取消也未投过。
    /// 不删除元素 —— 取消由 `SimWorld::is_cancelled` 过滤,
    /// 「已投过」由投递台账过滤。台账是**调用方在取走之后**记账的,
    /// 所以本方法仍是纯投影,可被审计代码安全地反复查询。
    #[must_use]
    pub fn pull(&self, recipient: i32, at: i32) -> Vec<Rc<MessageEnvelope>> {
        let mut result = Vec::new();

        // 变更留痕(PERF-ROUTING-03-R1):旧实现逐条全扫 by_recipient(更早的
        // 版本用 lo/hi 双界 + break,高位是 recipient,一旦某 recipient 的 key
        // 超过 hi,break 便终止整个扫描,后面其他 recipient 的消息全部丢失 ——
        // 当时为修正确性退成了 O(N) 全扫)。现在键为 (recipient, arrivesAt,
        // messageId) 元组,recipient 居首,有界区间查询天然安全:
        // 只访问指定 recipient 且 arrivesAt ≤ at 的记录,O(log N + 命中数)。
        let lower = (recipient, i32::MIN, MessageId { value: 0 });
        let upper = (recipient, at, MessageId { value: u64::MAX });
        let cancelled = self.world.borrow().cancelled_snapshot();
        for (_key, env) in self.by_recipient.range(lower..=upper) {
            if cancelled.contains(&env.id.value) {
                continue; // 撤回/拦截 → 不投递
            }
            if self.delivered_copies.contains(&(env.id, env.to)) {
                continue; // 已投过 → 不重投
            }
            result.push(Rc::clone(env));
        }

        result
    }

    /// 按 id 查消息(含已取消的)—— 审计/因果链用,返回第一份副本。
    #[must_use]
    pub fn try_get(&self, id: MessageId) -> Option<Rc<MessageEnvelope>> {
        self.by_message
            .get(&id.value)
            .and_then(|copies| copies.first())
            .map(Rc::clone)
    }

    /// 取某条消息的全部收件副本(稳定排序: to asc)。
    #[must_use]
    pub fn copies_of(&self, id: MessageId) -> Vec<Rc<MessageEnvelope>> {
        let Some(copies) = self.by_message.get(&id.value) else {
            return Vec::new();
        };
        let mut sorted = copies.clone();
        sorted.sort_by_key(|e| e.to);
        sorted
    }
}

impl RoutePlanner for InFlightQueue {
    /// 队列自身不做收件人裁决 —— 那是调用方的判定权。
    ///
    /// # Panics
    /// C# 抛 `SimConfigurationException`(装配错误,引擎无默认路由策略);
    /// Rust 对应 panic —— trait 面不携带 Result,装配错误属于程序错误而非
    /// 数据错误(硬约束 5:响亮失败,不静默)。
    fn decide(&self, _envelope: &MessageEnvelope, _view: &WorldView) -> Vec<RoutedRecipient> {
        panic!(
            "InFlightQueue does not decide recipients. Inject a real IRoutePlanner \
             (engine has no default routing policy — see ADR-0009 D4)."
        );
    }

    /// 默认拉取实现 —— 调用方可覆盖(如"附庸只收到宗主转发的")。
    fn pull_for(&self, recipient: i32, at: i32, _view: &WorldView) -> Vec<Rc<MessageEnvelope>> {
        self.pull(recipient, at)
    }
}

//! PERF-ROUTING-03-R1 —— InFlightQueue 复合键索引的边界与差分测试。
//!
//! 三套实现互为参照:
//!   * `InFlightQueue` —— 被测新实现(BTreeMap<(i32,i32,MessageId)> 区间查询);
//!   * `NaiveReference` —— 朴素线性参考(全量 Vec 过滤 + 排序,直接实现
//!     文档不变量 6:(recipient asc, arrivesAt asc, messageId asc));
//!   * `LegacyPackedQueue` —— 旧位打包实现的**忠实拷贝**(u64 键 + 全扫 Pull),
//!     仅作差分参照:在其合法域内(recipient/arrivesAt ∈ [0, 65535])与
//!     新实现比较结果集合;其已知位宽缺陷用专门用例钉死,防回归。

use std::cell::RefCell;
use std::collections::{BTreeMap, HashMap, HashSet};
use std::rc::Rc;

use shadow_empire_sim::error::SimError;
use shadow_empire_sim::events::envelope::{MessageEnvelope, MessageId, PayloadRef, TrustLevel};
use shadow_empire_sim::events::routing::InFlightQueue;
use shadow_empire_sim::world::fact::{CauseRef, FactId, MessageCancelledFact};
use shadow_empire_sim::world::sim_world::{SharedSimWorld, SimWorld};

// ============================================================================
// 公共工具
// ============================================================================

/// 构造信封:issued_at = min(0, arrives_at) 保证 ≤ arrives_at(负到达也合法)。
fn env(id: u64, to: i32, arrives_at: i32) -> Rc<MessageEnvelope> {
    Rc::new(
        MessageEnvelope::new(
            MessageId { value: id },
            1,
            to,
            "test",
            PayloadRef::empty("test.v1"),
            arrives_at.min(0),
            arrives_at,
            TrustLevel::Medium,
            CauseRef::NONE,
        )
        .unwrap(),
    )
}

fn queue() -> (SharedSimWorld, InFlightQueue) {
    let world: SharedSimWorld = Rc::new(RefCell::new(SimWorld::new(42)));
    let q = InFlightQueue::new(Rc::clone(&world));
    (world, q)
}

/// 往世界史追一条取消事实(fact id 用递增 seq 保证唯一;at=0 ≥ 初始 tick)。
fn cancel_msg(world: &SharedSimWorld, seq: &mut i32, id: MessageId) {
    world
        .borrow_mut()
        .append(Rc::new(MessageCancelledFact {
            id: FactId::new_id(42, 0, *seq),
            at: 0,
            cause: CauseRef::NONE,
            message_id: id,
            reason: None,
        }))
        .unwrap();
    *seq += 1;
}

/// Pull 结果投影为 (id.value, to) 序列,便于断言与差分比较。
fn projection(pulls: &[Rc<MessageEnvelope>]) -> Vec<(u64, i32)> {
    pulls.iter().map(|e| (e.id.value, e.to)).collect()
}

/// 确定性 LCG(差分测试不依赖外部 rand crate —— 零依赖约束)。
struct Lcg(u64);
impl Lcg {
    fn next(&mut self) -> u64 {
        self.0 = self
            .0
            .wrapping_mul(6_364_136_223_846_793_005)
            .wrapping_add(1_442_695_040_888_963_407);
        self.0 >> 11
    }
    fn pick<T: Copy>(&mut self, xs: &[T]) -> T {
        xs[(self.next() % xs.len() as u64) as usize]
    }
}

// ============================================================================
// 朴素参考实现 —— 文档不变量的直译
// ============================================================================

struct NaiveReference {
    copies: Vec<Rc<MessageEnvelope>>,
    delivered: HashSet<(MessageId, i32)>,
    cancelled: HashSet<u64>,
    seen: HashSet<(MessageId, i32)>, // (MessageId, RecipientId) 唯一
}

impl NaiveReference {
    fn new() -> Self {
        NaiveReference {
            copies: Vec::new(),
            delivered: HashSet::new(),
            cancelled: HashSet::new(),
            seen: HashSet::new(),
        }
    }

    /// 已入队则返回 false(对应新实现的 Err)。
    fn append(&mut self, env: &Rc<MessageEnvelope>) -> bool {
        if !self.seen.insert((env.id, env.to)) {
            return false;
        }
        self.copies.push(Rc::clone(env));
        true
    }

    fn record_delivered(&mut self, env: &MessageEnvelope) {
        self.delivered.insert((env.id, env.to));
    }

    fn cancel(&mut self, id: MessageId) {
        self.cancelled.insert(id.value);
    }

    /// O(N) 过滤 + 稳定排序:(arrivesAt asc, messageId asc) —— recipient 已过滤。
    fn pull(&self, recipient: i32, at: i32) -> Vec<(u64, i32)> {
        let mut picked: Vec<_> = self
            .copies
            .iter()
            .filter(|e| e.to == recipient && e.arrives_at <= at)
            .filter(|e| !self.cancelled.contains(&e.id.value))
            .filter(|e| !self.delivered.contains(&(e.id, e.to)))
            .cloned()
            .collect();
        picked.sort_by_key(|e| (e.arrives_at, e.id.value));
        picked.iter().map(|e| (e.id.value, e.to)).collect()
    }

    fn count(&self) -> usize {
        self.copies.len()
    }
}

// ============================================================================
// 旧位打包实现的忠实拷贝 —— 仅测试参照(PERF-ROUTING-03-R1 之前的代码)
// ============================================================================

struct LegacyPackedQueue {
    by_recipient: BTreeMap<u64, Vec<Rc<MessageEnvelope>>>,
    by_copies: HashMap<u64, Rc<MessageEnvelope>>,
    delivered_copies: HashSet<u64>,
}

impl LegacyPackedQueue {
    fn new() -> Self {
        LegacyPackedQueue {
            by_recipient: BTreeMap::new(),
            by_copies: HashMap::new(),
            delivered_copies: HashSet::new(),
        }
    }

    // 去重键 = messageId(48) | recipient(16) —— recipient 截 u16,越界即碰撞
    fn make_copy_key(id: MessageId, recipient: i32) -> u64 {
        (id.value & 0xFFFF_FFFF_FFFF) | ((recipient as u16 as u64) << 48)
    }

    // 主键 = recipient(32) | arrivesAt(16) | messageIdLow16(16)
    fn make_key(recipient: i32, arrives_at: i32, id: MessageId) -> u64 {
        ((recipient as u32 as u64) << 32)
            | ((arrives_at as u16 as u64) << 16)
            | (id.value & 0xFFFF)
    }

    fn append(&mut self, envelope: Rc<MessageEnvelope>) -> Result<(), SimError> {
        let copy_key = Self::make_copy_key(envelope.id, envelope.to);
        if self.by_copies.contains_key(&copy_key) {
            return Err(SimError::Configuration(format!(
                "Duplicate message copy in InFlightQueue: {} -> agent {}",
                envelope.id, envelope.to
            )));
        }
        self.by_copies.insert(copy_key, Rc::clone(&envelope));
        let key = Self::make_key(envelope.to, envelope.arrives_at, envelope.id);
        self.by_recipient.entry(key).or_default().push(envelope);
        Ok(())
    }

    /// 旧实现语义:全索引逐条扫描,按位段提取过滤。
    fn pull(&self, recipient: i32, at: i32, cancelled: &HashSet<u64>) -> Vec<(u64, i32)> {
        let mut result = Vec::new();
        for (key, list) in &self.by_recipient {
            let key_recipient = ((key >> 32) as u32) as i32;
            if key_recipient != recipient {
                continue;
            }
            let key_arrives = ((key >> 16) & 0xFFFF) as i32;
            if key_arrives > at {
                continue;
            }
            for env in list {
                if cancelled.contains(&env.id.value) {
                    continue;
                }
                if self
                    .delivered_copies
                    .contains(&Self::make_copy_key(env.id, env.to))
                {
                    continue;
                }
                result.push((env.id.value, env.to));
            }
        }
        result
    }

    fn count(&self) -> usize {
        self.by_copies.len()
    }
}

// ============================================================================
// 边界用例(任务第三阶段清单逐项)
// ============================================================================

/// recipient 负数及超出 u16:新键 i32 原生承载,互不串扰。
/// 旧实现里 (-1, 65535) 与 (1, 65537) 是碰撞对 —— 用例钉死。
#[test]
fn recipient_negative_and_beyond_u16_are_isolated() {
    let (_world, mut q) = queue();
    // 低 16 位相同,逼出旧键的 recipient 段碰撞
    q.append(env(0x0001_00AB, -1, 10)).unwrap();
    q.append(env(0x0002_00AB, 65_535, 10)).unwrap();
    q.append(env(0x0003_00AB, 1, 10)).unwrap();
    q.append(env(0x0004_00AB, 65_537, 10)).unwrap();
    q.append(env(0x0005_00AB, -65_536, 10)).unwrap();
    q.append(env(0x0006_00AB, i32::MAX, 10)).unwrap();

    for (recipient, expected_id) in [
        (-1, 0x0001_00AB),
        (65_535, 0x0002_00AB),
        (1, 0x0003_00AB),
        (65_537, 0x0004_00AB),
        (-65_536, 0x0005_00AB),
        (i32::MAX, 0x0006_00AB),
    ] {
        assert_eq!(
            projection(&q.pull(recipient, 10)),
            vec![(expected_id, recipient)],
            "recipient {recipient} 收到错误副本"
        );
        assert_eq!(q.pull(recipient, 9).len(), 0, "recipient {recipient} 未到期却有消息");
    }
    assert_eq!(q.count(), 6);
}

/// arrives_at 超出 u16:旧键回绕(65536→0 导致"未到先达"),新键按真实值过滤。
#[test]
fn arrives_at_beyond_u16_is_not_wrapped() {
    let (_world, mut q) = queue();
    q.append(env(0x0100_0001, 7, 65_535)).unwrap();
    let far = env(0x0100_0002, 7, 65_536);
    q.append(Rc::clone(&far)).unwrap();
    q.append(env(0x0100_0003, 7, 65_537)).unwrap();
    q.append(env(0x0100_0004, 7, 100_000)).unwrap();

    // 到期边界逐 tick 收紧:65_535 时只有第一条;65_536 起第二条才可见
    assert_eq!(q.pull(7, 65_534).len(), 0);
    assert_eq!(projection(&q.pull(7, 65_535)), vec![(0x0100_0001, 7)]);
    assert_eq!(
        projection(&q.pull(7, 65_536)),
        vec![(0x0100_0001, 7), (0x0100_0002, 7)]
    );
    assert_eq!(
        projection(&q.pull(7, 100_000)),
        vec![(0x0100_0001, 7), (0x0100_0002, 7), (0x0100_0003, 7), (0x0100_0004, 7)]
    );

    // 旧实现对照:arrives_at=65536 打包成 0,在 at=0 就被误投(证明缺陷存在)
    let mut legacy = LegacyPackedQueue::new();
    legacy.append(Rc::clone(&far)).unwrap();
    assert_eq!(
        legacy.pull(7, 0, &HashSet::new()),
        vec![(0x0100_0002, 7)],
        "旧实现应在此暴露回绕缺陷(未到先达)"
    );
}

/// 跨 65536 Tick 的连续 Pull:以世界线推进的口径逐 tick 验证单调可见性。
#[test]
fn pull_across_65536_tick_boundary_is_monotonic() {
    let (_world, mut q) = queue();
    let at_edge = env(0x0200_0001, 3, 65_534);
    let over_edge = env(0x0200_0002, 3, 65_536);
    let far_future = env(0x0200_0003, 3, 131_072);
    for e in [&at_edge, &over_edge, &far_future] {
        q.append(Rc::clone(e)).unwrap();
    }

    for tick in 65_530..=65_540 {
        let visible = projection(&q.pull(3, tick));
        let expected: Vec<(u64, i32)> = [
            (0x0200_0001, 65_534),
            (0x0200_0002, 65_536),
        ]
        .into_iter()
        .filter(|&(_, arrives)| arrives <= tick)
        .map(|(id, _)| (id, 3)) // 投影 = (id.value, to);本例收件人恒为 3
        .collect();
        assert_eq!(visible, expected, "tick {tick} 可见集错误");
    }
    assert_eq!(q.pull(3, 131_071).len(), 2);
    assert_eq!(q.pull(3, 131_072).len(), 3);
}

/// 同 recipient、同 arrives_at、不同完整 MessageId(低 16 位相同):
/// 旧键只进低 16 位 → 同桶退化为插入序;新键按完整 id 升序(不变量 6)。
#[test]
fn same_bucket_distinct_full_message_ids_sort_by_full_id() {
    let (_world, mut q) = queue();
    // 故意按"降序"插入,验证排序来自键而非插入序;两条 id 低 16 位同为 0x0007
    q.append(env(0x0002_0007, 5, 30)).unwrap();
    q.append(env(0x0001_0007, 5, 30)).unwrap();
    q.append(env(0x8000_0007, 5, 30)).unwrap();

    assert_eq!(
        projection(&q.pull(5, 30)),
        vec![(0x0001_0007, 5), (0x0002_0007, 5), (0x8000_0007, 5)]
    );
    assert_eq!(q.count(), 3);
    assert_eq!(q.distinct_message_count(), 3);

    // 旧实现对照:同桶 = 同键 = 同一个 Vec → 保持插入序,违反不变量 6
    let mut legacy = LegacyPackedQueue::new();
    legacy.append(env(0x0002_0007, 5, 30)).unwrap();
    legacy.append(env(0x0001_0007, 5, 30)).unwrap();
    assert_eq!(
        legacy.pull(5, 30, &HashSet::new()),
        vec![(0x0002_0007, 5), (0x0001_0007, 5)],
        "旧实现应在此暴露同桶插入序缺陷"
    );
}

/// 非顺序 append:乱序到达时间的消息,Pull 仍按 (arrivesAt asc, messageId asc)。
#[test]
fn non_sequential_append_yields_sorted_pull() {
    let (_world, mut q) = queue();
    let inputs = [
        (0x000A_0001, 40),
        (0x0009_0002, 10),
        (0x000B_0003, 40),
        (0x0008_0004, 10),
        (0x0007_0005, 70),
    ];
    for (id, arrives) in inputs {
        q.append(env(id, 9, arrives)).unwrap();
    }
    assert_eq!(
        projection(&q.pull(9, 100)),
        vec![(0x0008_0004, 9), (0x0009_0002, 9), (0x000A_0001, 9), (0x000B_0003, 9), (0x0007_0005, 9)]
    );
    // 中途快照:只看到已到期部分,顺序不变
    assert_eq!(projection(&q.pull(9, 40)), vec![(0x0008_0004, 9), (0x0009_0002, 9), (0x000A_0001, 9), (0x000B_0003, 9)]);
    assert_eq!(projection(&q.pull(9, 9)), Vec::<(u64, i32)>::new());
}

/// 重复 Pull:结果稳定、队列无副作用(计数不变、台账不变)。
#[test]
fn repeated_pull_is_stable_and_non_destructive() {
    let (world, mut q) = queue();
    let mut seq = 0;
    q.append(env(0x0300_0001, 2, 5)).unwrap();
    q.append(env(0x0300_0002, 2, 6)).unwrap();
    cancel_msg(&world, &mut seq, MessageId { value: 0x0300_0002 });

    let first = projection(&q.pull(2, 10));
    assert_eq!(first, vec![(0x0300_0001, 2)]);
    for _ in 0..3 {
        assert_eq!(projection(&q.pull(2, 10)), first);
    }
    assert_eq!(q.count(), 2, "Pull 不得删除");
    assert_eq!(q.delivered_copy_count(), 0, "Pull 不得记账");
    assert_eq!(q.distinct_message_count(), 2);
}

/// 取消消息:Pull 过滤,但 try_get 仍可查(审计),计数不因取消变化。
#[test]
fn cancelled_message_is_filtered_but_still_queryable() {
    let (world, mut q) = queue();
    let mut seq = 0;
    let cancelled = env(0x0400_0001, 4, 5);
    let live = env(0x0400_0002, 4, 5);
    q.append(Rc::clone(&cancelled)).unwrap();
    q.append(Rc::clone(&live)).unwrap();
    cancel_msg(&world, &mut seq, cancelled.id);

    assert_eq!(projection(&q.pull(4, 10)), vec![(0x0400_0002, 4)]);
    assert!(q.try_get(cancelled.id).is_some(), "取消后仍可按 id 查到");
    assert!(world.borrow().is_cancelled(cancelled.id));
    assert_eq!(q.count(), 2, "取消不删除");
}

/// 已投递副本:台账按 (MessageId, RecipientId) 过滤,其他收件人不受影响。
#[test]
fn delivered_copy_filtered_only_for_that_recipient() {
    let (_world, mut q) = queue();
    let shared = env(0x0500_0001, 8, 5);
    let other = env(0x0500_0001, 9, 5); // 同 id 不同收件人
    let own = env(0x0500_0002, 8, 5);
    q.append(Rc::clone(&shared)).unwrap();
    q.append(other).unwrap();
    q.append(Rc::clone(&own)).unwrap();

    q.record_delivered(&shared);
    assert!(q.is_copy_delivered(shared.id, 8));
    assert!(!q.is_copy_delivered(shared.id, 9), "同 id 不同收件人是独立副本");
    assert_eq!(projection(&q.pull(8, 10)), vec![(0x0500_0002, 8)]);
    assert_eq!(projection(&q.pull(9, 10)), vec![(0x0500_0001, 9)]);
    assert_eq!(q.delivered_copy_count(), 1);

    // 幂等:重复记账不报错、计数不变
    q.record_delivered(&shared);
    assert_eq!(q.delivered_copy_count(), 1);

    // 台账快照是元组键
    let keys = q.get_delivered_copy_keys();
    assert!(keys.contains(&(shared.id, 8)));
    assert!(!keys.contains(&(shared.id, 9)));
}

/// 多收件人 fanout:一条消息 N 份副本,各自 Pull 各自投;重复入队同副本报错。
#[test]
fn fanout_to_many_recipients_each_gets_exactly_one_copy() {
    let (_world, mut q) = queue();
    let recipients = [1, 2, 65_536, -7];
    for to in recipients {
        q.append(env(0x0600_0001, to, 5)).unwrap();
    }
    assert_eq!(q.count(), 4);
    assert_eq!(q.distinct_message_count(), 1);

    for to in recipients {
        assert_eq!(projection(&q.pull(to, 5)), vec![(0x0600_0001, to)]);
    }
    // 独立台账:投给一部分收件人不影响其余
    q.record_delivered(&env(0x0600_0001, 1, 5));
    assert_eq!(q.pull(1, 5).len(), 0);
    assert_eq!(q.pull(2, 5).len(), 1, "未投过的收件人仍应收到");

    // 同 (MessageId, RecipientId) 重复入队 → Err(负 recipient 也不例外)
    assert!(matches!(
        q.append(env(0x0600_0001, -7, 5)),
        Err(SimError::Configuration(_))
    ));
    // recipient 越出 u16 的副本键也不碰撞(旧实现此处误判重复)
    assert!(q.append(env(0x0600_0002, 65_536, 5)).is_ok());
    assert!(q.append(env(0x0600_0002, 131_072, 5)).is_ok());
}

/// 无匹配收件人的 Pull:空队列 / 有数据但不匹配 / 巨大 tick,均空且无副作用。
#[test]
fn pull_without_matching_recipient_returns_empty() {
    let (_world, mut q) = queue();
    assert_eq!(q.pull(11, 1_000_000).len(), 0, "空队列");

    q.append(env(0x0700_0001, 12, 5)).unwrap();
    q.append(env(0x0700_0002, 13, 65_536)).unwrap();
    assert_eq!(q.pull(14, 1_000_000).len(), 0, "收件人不匹配");
    assert_eq!(q.pull(-3, 1_000_000).len(), 0, "负收件人不匹配");
    assert_eq!(q.pull(12, 4).len(), 0, "收件人匹配但未到期");
    assert_eq!(q.count(), 2, "无匹配 Pull 不得改动队列");
}

/// 重复入队(元组去重键)在各边界域下都必须报错。
#[test]
fn duplicate_enqueue_is_rejected_in_all_domains() {
    let (_world, mut q) = queue();
    q.append(env(0x0800_0001, -1, 5)).unwrap();
    q.append(env(0x0800_0001, 65_537, 5)).unwrap();
    assert!(q.append(env(0x0800_0001, -1, 5)).is_err());
    assert!(q.append(env(0x0800_0001, 65_537, 5)).is_err());
    // 同 recipient 同 arrives,不同 id → 不算重复
    assert!(q.append(env(0x0800_0002, -1, 5)).is_ok());
}

/// 负 arrives_at(issued_at 同为负):i32 全域承载(旧键截 u16 会回绕)。
#[test]
fn negative_arrives_at_is_supported() {
    let (_world, mut q) = queue();
    q.append(env(0x0900_0001, 6, -10)).unwrap();
    let late = env(0x0900_0002, 6, -5);
    q.append(late).unwrap();

    assert_eq!(q.pull(6, -11).len(), 0);
    assert_eq!(projection(&q.pull(6, -10)), vec![(0x0900_0001, 6)]);
    assert_eq!(projection(&q.pull(6, 0)), vec![(0x0900_0001, 6), (0x0900_0002, 6)]);
}

/// MessageId 高位截断碰撞(≥48 位)—— 旧副本键/主键只保留 id 低 48/16 位,
/// 同 seed、同 seq、同 recipient、tick 相差 65536 的两条消息在旧键下完全塌缩。
/// `MessageId::new_id` 布局:高 32 位 = tick、中 16 位 = seq、低 16 位 = seed 前缀,
/// tick=0 与 tick=65_536 恰好只差第 48 位起的 tick 段 —— 确定性构造,非随机覆盖。
#[test]
fn message_id_high_bits_truncation_collision_is_fixed() {
    // 同 seed 同 seq,tick 相差 65_536 → 完整 id 不同,但低 48 位全同
    let first = MessageId::new_id(42, 0, 7).unwrap();
    let second = MessageId::new_id(42, 65_536, 7).unwrap();
    assert_ne!(first, second, "完整 MessageId 必须可区分两条消息");
    assert_eq!(first.value & 0xFFFF_FFFF_FFFF, second.value & 0xFFFF_FFFF_FFFF,
        "构造前提:两条 id 的低 48 位(旧副本键的键域)完全相同");
    assert_eq!(first.value & 0xFFFF, second.value & 0xFFFF,
        "构造前提:低 16 位(旧主键的 id 段)也相同");

    // 旧算法证明:副本键与主键双双碰撞
    let recipient = 9;
    assert_eq!(
        LegacyPackedQueue::make_copy_key(first, recipient),
        LegacyPackedQueue::make_copy_key(second, recipient),
        "旧副本键(48 位掩码)应在此暴露高位截断碰撞"
    );
    assert_eq!(
        LegacyPackedQueue::make_key(recipient, 10, first),
        LegacyPackedQueue::make_key(recipient, 10, second),
        "旧主键(低 16 位 id 段)应在此暴露同桶塌缩"
    );
    // 旧实现后果:第二条副本被判"重复入队"直接拒收 —— 消息丢失
    let mut legacy = LegacyPackedQueue::new();
    legacy.append(env(first.value, recipient, 10)).unwrap();
    assert!(
        legacy.append(env(second.value, recipient, 10)).is_err(),
        "旧实现应在此暴露高位截断误判重复"
    );
    assert_eq!(legacy.count(), 1, "旧实现只存下了第一条消息");

    // 新实现:两条消息同时保存、分别可见、按 (arrivesAt, messageId) 稳定排序
    let (_world, mut q) = queue();
    q.append(env(first.value, recipient, 10)).unwrap();
    q.append(env(second.value, recipient, 65_546)).unwrap();
    assert_eq!(q.count(), 2, "新实现必须同时保存两条消息");
    assert_eq!(q.distinct_message_count(), 2);
    assert_eq!(q.pull(recipient, 65_545).len(), 1, "未到期的不应可见");
    assert_eq!(
        projection(&q.pull(recipient, 65_546)),
        vec![(first.value, recipient), (second.value, recipient)],
        "新实现必须把两条消息各自投出"
    );

    // 投递台账不串号:记一条不影响另一条,快照里是两个独立键
    q.record_delivered(&env(first.value, recipient, 10));
    assert!(q.is_copy_delivered(first, recipient));
    assert!(!q.is_copy_delivered(second, recipient), "台账不得把两条消息误判为同一副本");
    assert_eq!(
        projection(&q.pull(recipient, 65_546)),
        vec![(second.value, recipient)],
        "已投递的第一条被过滤,第二条仍可投"
    );
    q.record_delivered(&env(second.value, recipient, 65_546));
    let keys = q.get_delivered_copy_keys();
    assert_eq!(keys.len(), 2, "台账必须区分两条消息");
    assert!(keys.contains(&(first, recipient)));
    assert!(keys.contains(&(second, recipient)));
    assert_eq!(q.pull(recipient, 65_546).len(), 0);
}

// ============================================================================
// 差分测试
// ============================================================================

/// 随机差分:新实现 vs 朴素参考 —— 结果集合与顺序全等。
/// 域刻意覆盖旧键的全部碰撞/回绕点(负 recipient、>u16 recipient、
/// >u16 arrivesAt、同低 16 位的完整 MessageId、低 48 位全同的高位截断 id)。
#[test]
fn differential_randomized_against_naive_reference() {
    let (world, mut q) = queue();
    let mut reference = NaiveReference::new();
    let mut rng = Lcg(0x5EED_0001);
    let mut fact_seq = 0;

    let recipients = [-1, 0, 1, 7, 65_535, 65_536, 123_456];
    let arrivals = [0, 3, 65_535, 65_536, 65_537, 100_000];
    let mut next_id: u64 = 1;

    for _ in 0..2_000 {
        let op = rng.next() % 100;
        if op < 50 {
            // 追加:偶发低 16 位碰撞 + 偶发重复 (id, to) + 确定性高位截断域
            // (每 5 条置起第 48 位,构造低 48 位全同的高位碰撞对 —— 钉死旧键缺陷域)
            let to = rng.pick(&recipients);
            let arrives = rng.pick(&arrivals);
            let low = if rng.next().is_multiple_of(4) { 0x0042 } else { next_id & 0xFFFF };
            let high = if next_id.is_multiple_of(5) { 0x0001_0000_0000_0000 } else { 0 };
            let id = ((next_id & 0xFFFF_FFFF_FFFF_0000) | low) | high;
            next_id += 1;
            let e = env(id, to, arrives);
            let accepted_new = q.append(Rc::clone(&e)).is_ok();
            let accepted_ref = reference.append(&e);
            assert_eq!(accepted_new, accepted_ref, "重复判定不一致: id={id:#x} to={to}");
        } else if op < 65 {
            // 记账已投递:取最近一次 pull 的命中(简化:随机挑一条在途副本)
            let to = rng.pick(&recipients);
            let due = q.pull(to, 100_000);
            if let Some(e) = due.last() {
                reference.record_delivered(e);
                q.record_delivered(e);
            }
        } else if op < 77 {
            // 取消:挑一条已入队副本,世界史 + 参考同步记
            let to = rng.pick(&recipients);
            let due = q.pull(to, 100_000);
            if let Some(e) = due.first() {
                cancel_msg(&world, &mut fact_seq, e.id);
                reference.cancel(e.id);
            }
        } else {
            // Pull:任意 (recipient, at) 组合,集合与顺序全等
            let to = rng.pick(&recipients);
            let at = rng.pick(&arrivals);
            assert_eq!(
                projection(&q.pull(to, at)),
                reference.pull(to, at),
                "Pull 差分不一致: recipient={to} at={at}"
            );
        }
        assert_eq!(q.count(), reference.count(), "在途计数漂移");
    }

    // 收尾:全域终态比对
    for &to in &recipients {
        for &at in &arrivals {
            assert_eq!(
                projection(&q.pull(to, at)),
                reference.pull(to, at),
                "终态差分不一致: recipient={to} at={at}"
            );
        }
    }
    assert!(q.count() > 0);
    assert!(q.delivered_copy_count() > 0);
    assert!(fact_seq > 0);
}

/// 旧实现在其合法域内(recipient/arrivesAt ∈ [0,65535]、低 16 位无碰撞)的
/// 结果集合必须与新实现一致 —— 证明优化没有回归既有正确行为。
#[test]
fn differential_legacy_within_valid_domain_sets_match() {
    let mut rng = Lcg(0x5EED_0002);
    let (world, mut q) = queue();
    let mut legacy = LegacyPackedQueue::new();
    let mut cancelled: HashSet<u64> = HashSet::new();
    let mut fact_seq = 0;

    let recipients = [0, 1, 99, 65_534, 65_535];
    let arrivals = [0, 1, 999, 65_535];
    // id 从 0x1000 起每轮 +1:保证唯一且低 16 位唯一
    for seq in 0x1000..0x1000 + 800 {
        let to = rng.pick(&recipients);
        let arrives = rng.pick(&arrivals);
        let id = seq;
        let e = env(id, to, arrives);
        assert!(q.append(Rc::clone(&e)).is_ok());
        assert!(legacy.append(e).is_ok());
        // 偶发取消与记账(两侧同步)
        if rng.next().is_multiple_of(10) {
            cancel_msg(&world, &mut fact_seq, MessageId { value: id });
            cancelled.insert(id);
        }
    }

    for &to in &recipients {
        for &at in &arrivals {
            // 旧实现同键桶保持插入序,而新实现按 messageId 排序:合法域内
            // 每条 id 的低 16 位唯一 → 键序与全 id 序一致,顺序也可比
            assert_eq!(
                projection(&q.pull(to, at)),
                legacy.pull(to, at, &cancelled),
                "合法域差分: recipient={to} at={at}"
            );
        }
    }
    assert_eq!(q.count(), legacy.count());
}

/// 旧实现的 recipient 截断碰撞(D1):新实现必须消除断言的这两类错。
#[test]
fn legacy_recipient_truncation_defects_are_fixed() {
    // 旧:(MessageId, to=65536) 的副本键塌缩成 to=0 → 与 to=0 误判重复
    let mut legacy = LegacyPackedQueue::new();
    let shared = env(0x0A00_0001, 65_536, 5);
    assert!(legacy.append(Rc::clone(&shared)).is_ok());
    assert!(legacy.append(env(0x0A00_0001, 0, 5)).is_err(), "旧实现应在此暴露 recipient 碰撞误判");

    // 新:65536 与 0 是不同副本,各自独立投递
    let (_world, mut q) = queue();
    q.append(Rc::clone(&shared)).unwrap();
    q.append(env(0x0A00_0001, 0, 5)).unwrap();
    assert_eq!(q.count(), 2);
    assert_eq!(projection(&q.pull(65_536, 5)), vec![(0x0A00_0001, 65_536)]);
    assert_eq!(projection(&q.pull(0, 5)), vec![(0x0A00_0001, 0)]);
    // 旧:台账把 65536 的投递错记到 0 头上(键碰撞)
    let mut legacy2 = LegacyPackedQueue::new();
    legacy2.append(env(0x0A00_0002, 1, 5)).unwrap();
    // 65537 截 u16 = 1 → 旧键碰撞,被判"重复入队"而拒绝
    assert!(
        legacy2.append(env(0x0A00_0002, 65_537, 5)).is_err(),
        "旧实现应在此暴露副本键碰撞误判重复"
    );
    assert_eq!(legacy2.count(), 1, "旧实现 (1, 65537) 副本键碰撞只能入队一条");
    // 新:两条都在
    let (_world2, mut q2) = queue();
    q2.append(env(0x0A00_0002, 1, 5)).unwrap();
    q2.append(env(0x0A00_0002, 65_537, 5)).unwrap();
    assert_eq!(q2.count(), 2);
}

//! PERF-ROUTING-03-R1 —— InFlightQueue 路由性能对照基准。
//!
//! 同一二进制内置**旧位打包实现的忠实拷贝**(LegacyPackedQueue,与
//! PERF-ROUTING-03-R1 之前的 routing.rs 逐语义一致)与新实现(BTreeMap
//! 复合键 + 区间查询),交错测量 —— 消除跨构建/跨进程的环境漂移。
//!
//! 运行:`cargo run --release -p shadow-empire-sim --example routing_bench`
//!
//! 口径:
//!   * append —— 建满整个队列的耗时 → ns/副本、副本/秒;
//!   * pull —— 交付轮(每个收件人一次 Pull)耗时 → ns/次、副本/次;
//!   * 每场景:预热 1 轮 + 命中校验 1 轮(均**不计时**),正式计时恰好 REPS 轮;
//!     实际计时样本数随输出打印,中位数/最小值只取自这些样本;
//!   * 测量顺序按轮次奇偶轮换:偶数轮 new → legacy,奇数轮 legacy → new
//!     (append 与 pull 各自独立轮换)—— 消除固定顺序带来的暖机/缓存偏置;
//!   * 新旧实现同场景同输入(确定性 LCG 生成),仅实现不同;
//!   * fanout>0 的场景为**严格 fanout**:副本按 `to = i / fanout` 确定性分配,
//!     每个收件人恰得 fanout 条副本(构造后断言校验,命中数也必须吻合);
//!     fanout=0 的场景收件人均匀随机(未控制 fanout,均值 ≈ 副本数/收件域)。

use std::cell::RefCell;
use std::collections::{BTreeMap, HashMap, HashSet};
use std::hint::black_box;
use std::rc::Rc;
use std::time::Instant;

use shadow_empire_sim::events::envelope::{MessageEnvelope, MessageId, PayloadRef, TrustLevel};
use shadow_empire_sim::events::routing::InFlightQueue;
use shadow_empire_sim::world::sim_world::{SharedSimWorld, SimWorld};

const REPS: usize = 5;

// ============================================================================
// 被测对象一:新实现(rust/sim 主实现)
// ============================================================================

struct NewQueue {
    inner: InFlightQueue,
}

impl NewQueue {
    fn new() -> Self {
        let world: SharedSimWorld = Rc::new(RefCell::new(SimWorld::new(42)));
        NewQueue {
            inner: InFlightQueue::new(world),
        }
    }
    fn append(&mut self, env: Rc<MessageEnvelope>) {
        let _ = self.inner.append(env); // 基准输入保证无重复
    }
    fn pull(&self, recipient: i32, at: i32) -> usize {
        self.inner.pull(recipient, at).len()
    }
}

// ============================================================================
// 被测对象二:旧位打包实现的忠实拷贝(PERF-ROUTING-03-R1 之前)
// ============================================================================

struct LegacyPackedQueue {
    by_recipient: BTreeMap<u64, Vec<Rc<MessageEnvelope>>>,
    by_copies: HashMap<u64, Rc<MessageEnvelope>>,
    delivered_copies: HashSet<u64>,
    cancelled: HashSet<u64>,
}

impl LegacyPackedQueue {
    fn new() -> Self {
        LegacyPackedQueue {
            by_recipient: BTreeMap::new(),
            by_copies: HashMap::new(),
            delivered_copies: HashSet::new(),
            cancelled: HashSet::new(),
        }
    }
    fn make_copy_key(id: MessageId, recipient: i32) -> u64 {
        (id.value & 0xFFFF_FFFF_FFFF) | ((recipient as u16 as u64) << 48)
    }
    fn make_key(recipient: i32, arrives_at: i32, id: MessageId) -> u64 {
        ((recipient as u32 as u64) << 32)
            | ((arrives_at as u16 as u64) << 16)
            | (id.value & 0xFFFF)
    }
    fn append(&mut self, envelope: Rc<MessageEnvelope>) {
        let copy_key = Self::make_copy_key(envelope.id, envelope.to);
        if self.by_copies.contains_key(&copy_key) {
            return;
        }
        self.by_copies.insert(copy_key, envelope.clone());
        let key = Self::make_key(envelope.to, envelope.arrives_at, envelope.id);
        self.by_recipient.entry(key).or_default().push(envelope);
    }
    /// 旧实现语义:全索引逐条扫描,按位段提取过滤。
    fn pull(&self, recipient: i32, at: i32) -> usize {
        let mut result = Vec::new();
        let cancelled = &self.cancelled;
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
                result.push(env.clone());
            }
        }
        result.len()
    }
}

// ============================================================================
// 输入生成(确定性,新旧同输入)
// ============================================================================

struct Lcg(u64);

impl Lcg {
    fn next(&mut self) -> u64 {
        self.0 = self
            .0
            .wrapping_mul(6_364_136_223_846_793_005)
            .wrapping_add(1_442_695_040_888_963_407);
        self.0 >> 11
    }
}

struct Input {
    /// (id.value, to, arrives_at) —— append 序列
    copies: Vec<(u64, i32, i32)>,
    /// pull 序列:(recipient, at)
    pulls: Vec<(i32, i32)>,
    /// 严格 fanout(0 = 未控制,收件人均匀随机)。
    fanout_hint: usize,
}

fn make_env(id: u64, to: i32, arrives_at: i32) -> Rc<MessageEnvelope> {
    Rc::new(
        MessageEnvelope::new(
            MessageId { value: id },
            1,
            to,
            "bench",
            PayloadRef::empty("bench.v1"),
            0,
            arrives_at,
            TrustLevel::Medium,
            shadow_empire_sim::world::fact::CauseRef::NONE,
        )
        .unwrap(),
    )
}

/// 生成一个场景的确定性输入。
/// `recip_pool`:收件人域大小(稀疏/稠密控制);`fanout_hint` > 0 时为严格
/// fanout(每收件人恰 `fanout_hint` 条副本,须有 `recip_pool * fanout_hint ==
/// total_copies`);= 0 时收件人均匀随机(未控制 fanout)。
/// `future_ratio`:远期消息占比;`horizon`:远期消息的到达偏移;
/// `pull_recip_pool`:pull 收件人域(含无匹配)。
fn gen_input(
    total_copies: usize,
    recip_pool: usize,
    fanout_hint: usize,
    future_ratio_pct: u64,
    horizon: i32,
    pull_recip_pool: usize,
    pulls_per_recipient: usize,
) -> Input {
    gen_input_ex(
        total_copies, recip_pool, fanout_hint, future_ratio_pct, horizon,
        pull_recip_pool, pulls_per_recipient, false,
    )
}

/// `no_match_only=true` 时 pull 序列整体落在收件人池之外(纯无匹配口径)。
#[allow(clippy::too_many_arguments)]
fn gen_input_ex(
    total_copies: usize,
    recip_pool: usize,
    fanout_hint: usize,
    future_ratio_pct: u64,
    horizon: i32,
    pull_recip_pool: usize,
    pulls_per_recipient: usize,
    no_match_only: bool,
) -> Input {
    let mut rng = Lcg(0xBACC_5EED);
    // fanout>0 = 严格 fanout(收件域×fanout 必须恰等于副本总量,断言于下);
    // fanout=0 = 未控制 fanout,收件人均匀随机
    let strict_fanout = fanout_hint > 0;
    if strict_fanout {
        assert_eq!(
            recip_pool.checked_mul(fanout_hint),
            Some(total_copies),
            "严格 fanout 要求 收件域×fanout == 副本总量"
        );
    }
    let mut copies = Vec::with_capacity(total_copies);
    // id 唯一:高 48 位顺序号,低 16 位固定(不参与去重,只影响旧键桶内顺序)
    for i in 0..total_copies {
        // 严格 fanout:按 `i / fanout` 分块确定性分配 —— 收件人 r 恰得
        // fanout_hint 条副本(区间 [r*f, (r+1)*f))
        let to = if strict_fanout {
            (i / fanout_hint) as i32
        } else {
            (rng.next() % recip_pool as u64) as i32
        };
        let future = rng.next() % 100 < future_ratio_pct;
        let arrives = if future { horizon } else { 10 };
        let id = ((i as u64) << 16) | 0x1234;
        copies.push((id, to, arrives));
    }

    // 构造后断言:严格 fanout 场景的每个收件人确实恰得 fanout_hint 条副本
    if strict_fanout {
        let mut per_recipient = vec![0usize; recip_pool];
        for &(_, to, _) in &copies {
            per_recipient[to as usize] += 1;
        }
        assert!(
            per_recipient.iter().all(|&c| c == fanout_hint),
            "严格 fanout 违约:实际每收件人副本数 ≠ {fanout_hint}"
        );
    }

    let mut pulls = Vec::new();
    for r in 0..pull_recip_pool {
        let recipient = if !no_match_only && r < recip_pool {
            r as i32
        } else {
            // 池外收件人 → 无匹配 Pull(新实现:空区间;旧实现:全扫描)
            recip_pool as i32 + 100_000 + r as i32
        };
        for _ in 0..pulls_per_recipient {
            pulls.push((recipient, 10));
        }
    }
    Input {
        copies,
        pulls,
        fanout_hint,
    }
}

fn load_new(input: &Input) -> NewQueue {
    let mut q = NewQueue::new();
    for &(id, to, arrives) in &input.copies {
        q.append(make_env(id, to, arrives));
    }
    q
}

fn load_legacy(input: &Input) -> LegacyPackedQueue {
    let mut q = LegacyPackedQueue::new();
    for &(id, to, arrives) in &input.copies {
        q.append(make_env(id, to, arrives));
    }
    q
}

fn run_pull_round(q: &mut dyn PullBench, input: &Input) -> (usize, usize) {
    let mut hits = 0usize;
    for &(recipient, at) in &input.pulls {
        hits += q.bench_pull(recipient, at);
    }
    (input.pulls.len(), hits)
}

trait PullBench {
    fn bench_pull(&mut self, recipient: i32, at: i32) -> usize;
}

impl PullBench for NewQueue {
    fn bench_pull(&mut self, recipient: i32, at: i32) -> usize {
        black_box(self.pull(recipient, at))
    }
}

impl PullBench for LegacyPackedQueue {
    fn bench_pull(&mut self, recipient: i32, at: i32) -> usize {
        black_box(self.pull(recipient, at))
    }
}

// ============================================================================
// 测量
// ============================================================================

fn median(xs: &[u128]) -> u128 {
    let mut xs = xs.to_vec();
    xs.sort_unstable();
    xs[xs.len() / 2]
}

fn bench(label: &str, input: &Input) {
    // ---- append 吞吐(队列冷建,计时恰好 REPS 轮,顺序按轮次奇偶轮换) ----
    let mut append_new = Vec::new();
    let mut append_legacy = Vec::new();
    for rep in 0..REPS {
        if rep % 2 == 0 {
            let t = Instant::now();
            black_box(load_new(input));
            append_new.push(t.elapsed().as_nanos());
            let t = Instant::now();
            black_box(load_legacy(input));
            append_legacy.push(t.elapsed().as_nanos());
        } else {
            let t = Instant::now();
            black_box(load_legacy(input));
            append_legacy.push(t.elapsed().as_nanos());
            let t = Instant::now();
            black_box(load_new(input));
            append_new.push(t.elapsed().as_nanos());
        }
    }

    // ---- pull 时延(热队列) ----
    // 预热 1 轮 + 命中校验 1 轮,均不计时;校验轮顺序反转(legacy → new)。
    let (mut hot_new, mut hot_legacy) = (load_new(input), load_legacy(input));
    run_pull_round(&mut hot_new, input);
    run_pull_round(&mut hot_legacy, input);
    let (n_pulls_l, hits_l) = run_pull_round(&mut hot_legacy, input);
    let (n_pulls, hits) = run_pull_round(&mut hot_new, input);
    assert_eq!(n_pulls, n_pulls_l);
    assert_eq!(hits, hits_l, "新旧命中数不一致 —— 基准输入损坏");
    // 严格 fanout 场景:命中数必须逐次吻合场景定义
    if input.fanout_hint > 0 {
        assert_eq!(
            hits,
            n_pulls * input.fanout_hint,
            "严格 fanout 违约:命中数 ≠ pull 次数 × fanout"
        );
    }

    // 正式计时恰好 REPS 轮(与预热/校验轮独立),顺序按轮次奇偶轮换
    let mut pull_new = Vec::new();
    let mut pull_legacy = Vec::new();
    for rep in 0..REPS {
        if rep % 2 == 0 {
            let t = Instant::now();
            run_pull_round(&mut hot_new, input);
            pull_new.push(t.elapsed().as_nanos());
            let t = Instant::now();
            run_pull_round(&mut hot_legacy, input);
            pull_legacy.push(t.elapsed().as_nanos());
        } else {
            let t = Instant::now();
            run_pull_round(&mut hot_legacy, input);
            pull_legacy.push(t.elapsed().as_nanos());
            let t = Instant::now();
            run_pull_round(&mut hot_new, input);
            pull_new.push(t.elapsed().as_nanos());
        }
    }

    let copies = input.copies.len();
    let fmt_ns = |nanos: u128, count: usize| -> f64 { nanos as f64 / count.max(1) as f64 };
    let med_new = median(&pull_new);
    let med_legacy = median(&pull_legacy);
    let min_new = *pull_new.iter().min().unwrap();
    let min_legacy = *pull_legacy.iter().min().unwrap();

    println!("### {label}");
    println!(
        "计时样本:append {} 轮、pull {} 轮(预热 1 + 命中校验 1 轮不计时);顺序按轮次奇偶轮换(偶数轮 new→legacy,奇数轮 legacy→new)",
        append_new.len(),
        pull_new.len()
    );
    println!(
        "| 场景 | 副本数 | pull 次数/轮 | | append 新 ns/副本 | append 旧 ns/副本 | append 加速 | | pull 新 ns/次 (中位) | pull 旧 ns/次 (中位) | pull 加速 | pull 新 ns/次 (最小) | pull 旧 ns/次 (最小) | 命中/次 |"
    );
    println!(
        "|---|---:|---:|---|---:|---:|---:|---|---:|---:|---:|---:|---:|---:|"
    );
    println!(
        "| {label} | {copies} | {} | | {:.0} | {:.0} | {:.2}x | | {:.0} | {:.0} | {:.1}x | {:.0} | {:.0} | {} |",
        input.pulls.len(),
        fmt_ns(median(&append_new), copies),
        fmt_ns(median(&append_legacy), copies),
        fmt_ns(median(&append_legacy), copies) / fmt_ns(median(&append_new), copies),
        fmt_ns(med_new, n_pulls),
        fmt_ns(med_legacy, n_pulls),
        fmt_ns(med_legacy, n_pulls) / fmt_ns(med_new, n_pulls),
        fmt_ns(min_new, n_pulls),
        fmt_ns(min_legacy, n_pulls),
        hits / n_pulls.max(1),
    );
    println!();
}

fn main() {
    println!("# PERF-ROUTING-03-R1 路由性能对照");
    println!();
    println!("环境:见 verify/routing-bench/results/env.txt;REPS={REPS}(正式计时轮数,预热/校验轮不计入);");
    println!("新旧同进程测量,顺序按轮次奇偶轮换:偶数轮 new→legacy,奇数轮 legacy→new(append 与 pull 各自独立);");
    println!("fanout>0 场景为严格 fanout(构造后断言 + 命中数断言),fanout=0 场景收件人均匀随机(未控制 fanout)");
    println!();

    // S1 主体规模:收件人数扩容(严格 fanout=3:每主体恰 3 副本,交付全量轮询)
    for &n in &[100usize, 500, 2_000] {
        let label: &'static str = match n {
            100 => "S1a 主体 N=100",
            500 => "S1b 主体 N=500",
            _ => "S1c 主体 N=2000",
        };
        bench(label, &gen_input(n * 3, n, 3, 0, 10, n, 1));
    }

    // S2 消息总量:副本总量扩容(收件人固定 200)
    for &c in &[10_000usize, 50_000, 200_000] {
        let label: &'static str = match c {
            10_000 => "S2a 总量 C=1万",
            50_000 => "S2b 总量 C=5万",
            _ => "S2c 总量 C=20万",
        };
        bench(label, &gen_input(c, 200, 0, 0, 10, 200, 1));
    }

    // S3 稀疏 vs 稠密 vs 单点热收件人(总量恒 6 万)
    bench(
        "S3a 稀疏(6000 收件域)",
        &gen_input(60_000, 6_000, 0, 0, 10, 6_000, 1),
    );
    bench(
        "S3b 稠密(200 收件域)",
        &gen_input(60_000, 200, 0, 0, 10, 200, 1),
    );
    bench(
        "S3c 单点热(1 收件域)",
        &gen_input(60_000, 1, 0, 0, 10, 1, 1),
    );

    // S4 无匹配收件人的 Pull(200 匹配 + 300 无匹配,各 1 次)
    bench(
        "S4 无匹配收件人",
        &gen_input_ex(60_000, 200, 0, 0, 10, 300, 1, true),
    );

    // S5 大量未来消息(90% 在 +100_000 tick 后到期)
    bench(
        "S5 90% 远期消息",
        &gen_input(60_000, 200, 0, 90, 100_010, 200, 1),
    );

    // S6 不同严格 fanout(总量恒 6 万:收件域随之收缩,每收件人恰 f 副本)
    for &f in &[1usize, 5, 20] {
        let label: &'static str = match f {
            1 => "S6a fanout=1",
            5 => "S6b fanout=5",
            _ => "S6c fanout=20",
        };
        bench(label, &gen_input(60_000, 60_000 / f, f, 0, 10, 60_000 / f, 1));
    }
}

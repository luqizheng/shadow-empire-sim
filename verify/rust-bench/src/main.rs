//! rust-bench · ShadowEmpire.Sim 引擎内核(Rust 主实现)性能基准
//!
//! 实验组(与 C# 侧 `verify/ShadowEmpire.Sim.Bench` 同构,读数可对照):
//!   A  主表        N ∈ {50,200,500,1000,2000} × {200,1000} tick,纯动作负载
//!   B  消息伸缩    扫主体数,每主体每 tick 1 条消息(fanout=1),含零消息基线
//!   C  路由代价    fanout 扫描 / 每主体消息数 k 扫描 / 大量已到期 / 大量未到期
//!   D  确定性      同种子重复运行,世界终态校验和必须逐位一致
//!   G  探索        N=10000 主体探索性测试
//!
//! 纪律:
//!   * 只测栈二(SimWorld 系);不碰引擎生产逻辑;零第三方依赖;
//!   * 一切随机走 SimRNG(流在装配期建好、长期持有);
//!   * LLM 战略层不装配 —— 引擎内核吞吐不含推理耗时;
//!   * 不静默跳过任何档位:资源不够就记录原因(见 group_g 的内存守卫)。

mod alloc;
mod harness;
mod seams;
mod stats;

use std::collections::BTreeSet;
use std::io::Write as _;
use std::process::Command;
use std::time::Instant;

use alloc::CountingAlloc;
use harness::{assert_run_invariants, BenchWorld, RunResult, TickSample};
use seams::{DelayMode, MessageLoad};

#[global_allocator]
static GLOBAL_ALLOC: CountingAlloc = CountingAlloc;

// ------------------------------------------------------------------
// 常量(与 C# 侧 Program.cs 对齐)
// ------------------------------------------------------------------
const WORLD_SEED: i32 = 20260927;
const WARMUP_TICKS: usize = 40;
const ROUTER_WARM_TICKS: usize = 20;
const ROUTER_WARM_AGENTS: usize = 200;
const ROUTER_WARM_K: i32 = 4;
const MAIN_TICKS: usize = 200;
const LONG_TICKS: usize = 1000;
const ROUTE_TICKS: usize = 25;
const ROUTE_SWEEP_TICKS: usize = 10;
const BACKLOG_TICKS: usize = 50;
const BACKLOG_AGENTS: usize = 1000;
const SIZES: [usize; 5] = [50, 200, 500, 1000, 2000];
const EXPLORATORY_AGENTS: usize = 10_000;
/// 探索档的内存守卫:投影 live 超过此值则跳过并记录原因(31 GB 物理内存留余量)。
const MAX_PROJECTED_LIVE_BYTES: u64 = 24 * 1024 * 1024 * 1024;
/// 长程分桶宽度。
const BUCKET_WIDTH: usize = 100;

const MB: f64 = 1024.0 * 1024.0;
const MS_PER_S: f64 = 1000.0;

fn dur_ms(d: std::time::Duration) -> f64 {
    d.as_secs_f64() * MS_PER_S
}

fn mb(bytes: u64) -> f64 {
    bytes as f64 / MB
}

// ------------------------------------------------------------------
// 原始结果落盘(逐行追加,中途失败也保住已完成的读数)
// ------------------------------------------------------------------
struct RawCsv {
    path: std::path::PathBuf,
}

impl RawCsv {
    fn new(path: std::path::PathBuf) -> Self {
        let mut f = std::fs::OpenOptions::new()
            .create(true)
            .append(true)
            .open(&path)
            .expect("无法创建 raw-summary.csv");
        if std::fs::metadata(&path).map_or(0, |m| m.len()) == 0 {
            writeln!(
                f,
                "group,scenario,agents,ticks,k,fanout,delay,total_ms,ms_per_tick,p50_ms,p95_ms,max_ms,act_s,facts,facts_per_tick,state_changed_facts,resolver_calls,driver_calls,submitted,msg_copies,msg_delivered,index_keys,routing_ms,observe_ms,perception_ms,tactical_ms,impact_ms,decay_ms,alloc_total_mb,alloc_live_mb,alloc_peak_mb,checksum,note"
            )
            .expect("写 CSV 表头失败");
        }
        RawCsv { path }
    }

    #[allow(clippy::too_many_lines)] // 表行字段多,单行展开最清晰
    fn write_run(&self, group: &str, scenario: &str, r: &RunResult, checksum: u64, note: &str) {
        let (p50, p95, mx) = r.tick_latency();
        let delay = match r.load.delay {
            DelayMode::Spread => "spread",
            DelayMode::Zero => "zero",
            DelayMode::Far(_) => "far",
        };
        let line = format!(
            "{},{},{},{},{},{},{},{:.3},{:.4},{:.4},{:.4},{:.4},{:.0},{},{:.1},{},{},{},{},{},{},{},{:.2},{:.2},{:.2},{:.2},{:.2},{:.2},{:.1},{:.1},{:.1},{:016X},{}",
            group,
            scenario,
            r.agents,
            r.ticks,
            r.load.per_agent_per_tick,
            r.load.fanout,
            delay,
            r.total_ms,
            r.ms_per_tick(),
            p50,
            p95,
            mx,
            r.actions_per_s(),
            r.fact_end - r.fact_start,
            r.facts_per_tick(),
            r.state_changed_facts,
            r.resolver_calls,
            r.driver_calls,
            r.submitted_total,
            r.msg_copies_sent,
            r.msg_delivered,
            r.index_keys,
            r.phase.routing,
            r.phase.observe,
            r.phase.perception,
            r.phase.tactical,
            r.phase.impact,
            r.phase.decay,
            mb(r.alloc_total_bytes),
            mb(r.alloc_live_bytes),
            mb(r.alloc_peak_bytes),
            checksum,
            note,
        );
        let mut f = std::fs::OpenOptions::new()
            .append(true)
            .open(&self.path)
            .expect("无法写入 raw-summary.csv");
        writeln!(f, "{line}").expect("写 CSV 行失败");
    }
}

/// 逐 tick 原始数据落盘。
fn write_pertick(tag: &str, samples: &[TickSample]) {
    let path = std::path::PathBuf::from(format!("results/pertick-{tag}.csv"));
    let mut f = std::fs::File::create(&path).expect("无法创建 pertick 文件");
    writeln!(
        f,
        "tick,total_us,routing_us,observe_us,perception_us,tactical_us,impact_us,decay_us,live_mb"
    )
    .expect("写 pertick 表头失败");
    for s in samples {
        writeln!(
            f,
            "{},{:.1},{:.1},{:.1},{:.1},{:.1},{:.1},{:.1},{:.1}",
            s.tick,
            s.total_us,
            s.routing_us,
            s.observe_us,
            s.perception_us,
            s.tactical_us,
            s.impact_us,
            s.decay_us,
            s.live_mb
        )
        .expect("写 pertick 行失败");
    }
}

// ------------------------------------------------------------------
// 环境信息(原始数据的一部分)
// ------------------------------------------------------------------
fn capture_env() -> String {
    let mut out = String::new();
    out.push_str(&format!(
        "os_family={}\nos={}\narch={}\n",
        std::env::consts::FAMILY,
        std::env::consts::OS,
        std::env::consts::ARCH
    ));
    if let Ok(o) = Command::new("cmd").args(["/c", "ver"]).output() {
        out.push_str(&format!(
            "windows_version={}\n",
            String::from_utf8_lossy(&o.stdout).trim()
        ));
    }
    if let Ok(o) = Command::new("rustc").arg("--version").output() {
        out.push_str(&format!(
            "rustc={}\n",
            String::from_utf8_lossy(&o.stdout).trim()
        ));
    }
    if let Ok(o) = Command::new("cargo").arg("--version").output() {
        out.push_str(&format!(
            "cargo={}\n",
            String::from_utf8_lossy(&o.stdout).trim()
        ));
    }
    if let Ok(p) = std::thread::available_parallelism() {
        out.push_str(&format!("available_parallelism={p}\n"));
    }
    // CPU 型号 / 逻辑核数 / 物理内存(PowerShell CIM;失败则标注 unknown)
    let ps = |script: &str| -> String {
        Command::new("powershell")
            .args(["-NoProfile", "-Command", script])
            .output()
            .map(|o| String::from_utf8_lossy(&o.stdout).trim().to_string())
            .unwrap_or_else(|_| "unknown".into())
    };
    out.push_str(&format!(
        "cpu={}\nlogical_processors_ps={}\ntotal_ram_gb={}\n",
        ps("(Get-CimInstance Win32_Processor).Name"),
        ps("(Get-CimInstance Win32_Processor).NumberOfLogicalProcessors"),
        ps("[math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory/1GB,1)")
    ));
    out.push_str(&format!(
        "build_profile=release(cargo 默认:opt-level=3,lto=false,codegen-units=16)\n\
         allocator=CountingAlloc(包装 std::alloc::System,原子计数,含全进程开销)\n\
         world_seed={WORLD_SEED}\n\
         warmup=每规模 {WARMUP_TICKS} tick(丢弃)+ 路由预热 N={ROUTER_WARM_AGENTS} k={ROUTER_WARM_K} × {ROUTER_WARM_TICKS} tick(丢弃)\n\
         repetitions=每配置测量 1 次;整套套件独立复跑验证稳定性;确定性用同种子双跑逐位校验\n"
    ));
    out
}

// ------------------------------------------------------------------
// 装配帮助
// ------------------------------------------------------------------
fn build(n: usize, load: MessageLoad) -> BenchWorld {
    BenchWorld::build(n, WORLD_SEED, load).expect("栈二装配失败")
}

/// 跑一个场景:测量 → 断言 → 校验和 → 世界摘要。
fn run_checked(w: &mut BenchWorld, ticks: usize) -> (RunResult, u64, String) {
    let r = w.run(ticks, true).expect("tick 推进失败");
    assert_run_invariants(w, &r);
    let cs = w.checksum(r.msg_delivered);
    let summary = w.describe();
    (r, cs, summary)
}

fn print_run_header(title: &str) {
    println!("\n=== {title} ===");
}

/// 长程分桶表(每 BUCKET_WIDTH tick 一桶,live 取桶末样本)。
fn print_buckets(samples: &[TickSample]) {
    println!(
        "    {:>10} {:>12} {:>12} {:>12} {:>12} {:>12} {:>6}",
        "tick 区间", "mean ms", "p50 ms", "p95 ms", "max ms", "live MB", "n"
    );
    let per_tick_ms: Vec<f64> = samples.iter().map(|s| s.total_us / MS_PER_S).collect();
    for (i, (m, p50, p95, mx, cnt)) in stats::buckets(&per_tick_ms, BUCKET_WIDTH).iter().enumerate() {
        let start = i * BUCKET_WIDTH;
        let live = samples[(start + cnt - 1).min(samples.len() - 1)].live_mb;
        println!(
            "    {:>4}-{:<5} {:>12.3} {:>12.3} {:>12.3} {:>12.3} {:>12.1} {:>6}",
            start,
            start + cnt - 1,
            m,
            p50,
            p95,
            mx,
            live,
            cnt
        );
    }
}

// ------------------------------------------------------------------
// 实验组
// ------------------------------------------------------------------
fn group_a(csv: &RawCsv) {
    print_run_header("EXPERIMENT A · 主表:纯动作负载,每主体每 tick 1 个动作,零消息");
    println!("  栈二:SimWorld / EventRouter / InFlightQueue / ActionSubmitter / ImpactPipeline / SimLoop(6 阶段)");
    println!("  动作注入:经 AiDriver(SimLoop 阶段③)—— 生产路径;无 LLM,无战略层");
    println!(
        "  {:>6} {:>7} {:>12} {:>12} {:>9} {:>12} {:>10} {:>10} {:>10} {:>8} {:>8}",
        "agents", "ticks", "wall(ms)", "ms/tick", "act/s", "facts", "facts/tick", "live(MB)", "alloc(MB)", "p50ms", "p95ms"
    );

    let mut pts_200: Vec<(f64, f64)> = Vec::new();
    for &n in &SIZES {
        for &ticks in &[MAIN_TICKS, LONG_TICKS] {
            let mut w = build(n, MessageLoad::none());
            let (r, cs, _) = run_checked(&mut w, ticks);
            let (p50, p95, mx) = r.tick_latency();
            println!(
                "  {:>6} {:>7} {:>12.1} {:>12.4} {:>9.0} {:>12} {:>10.0} {:>10.1} {:>10.1} {:>8.4} {:>8.4}",
                n,
                ticks,
                r.total_ms,
                r.ms_per_tick(),
                r.actions_per_s(),
                r.fact_end - r.fact_start,
                r.facts_per_tick(),
                mb(r.alloc_live_bytes),
                mb(r.alloc_total_bytes),
                p50,
                p95
            );
            println!(
                "         -> resolverCalls={} facts/call={:.2} driverCalls={} max={:.4} ms",
                r.resolver_calls,
                (r.fact_end - r.fact_start) as f64 / r.resolver_calls.max(1) as f64,
                r.driver_calls,
                mx
            );
            println!(
                "         -> 阶段 ms: routing={:.1} observe={:.1} perception={:.1} tactical={:.1} impact={:.1} decay={:.1}",
                r.phase.routing,
                r.phase.observe,
                r.phase.perception,
                r.phase.tactical,
                r.phase.impact,
                r.phase.decay
            );
            println!(
                "         -> WorldView 探针: RelationCount={} 历史可投影事实={} => 投影 {}",
                r.view_relation_count,
                r.view_projectable_facts,
                if r.view_projectable_facts == 0 { "恒空" } else { "非空" }
            );

            let tag = format!("A-N{n}-T{ticks}");
            write_pertick(&tag, &r.samples);
            csv.write_run("A", &format!("N{n}-T{ticks}"), &r, cs, "");

            if ticks == LONG_TICKS {
                print_buckets(&r.samples);
            } else {
                pts_200.push((n as f64, r.ms_per_tick()));
            }
        }
    }

    // 伸缩形状(N 维度,200 tick 窗口)
    println!("\n  伸缩形状(ms/tick = c·N^p,逐段经验指数,200 tick 窗口):");
    {
        let xs: Vec<f64> = pts_200.iter().map(|p| p.0).collect();
        let ys: Vec<f64> = pts_200.iter().map(|p| p.1).collect();
        for (x0, x1, p) in stats::segment_exponents(&xs, &ys) {
            println!("    {x0:.0} -> {x1:.0} :  p = {p:.3}");
        }
        let (a, b) = stats::linfit(&xs, &ys);
        println!("  线性拟合 ms/tick = a + b·N:a = {a:.4} ms,b = {b:.6} ms/主体");
    }
}

fn group_b(csv: &RawCsv) {
    print_run_header("EXPERIMENT B · 消息伸缩:每主体每 tick 1 条消息(fanout=1,延迟 0~1)");
    println!(
        "  {:>6} {:>7} {:>14} {:>14} {:>12} {:>12} {:>10} {:>10}",
        "agents", "ticks", "msg ms/tick", "base ms/tick", "倍数", "routing ms", "copies", "delivered"
    );
    for &n in &SIZES {
        let mut base = build(n, MessageLoad::none());
        let (r0, cs0, _) = run_checked(&mut base, ROUTE_TICKS);
        let mut msg = build(
            n,
            MessageLoad { per_agent_per_tick: 1, fanout: 1, delay: DelayMode::Spread },
        );
        let (r1, cs1, _) = run_checked(&mut msg, ROUTE_TICKS);
        let ratio = r1.ms_per_tick() / r0.ms_per_tick();
        println!(
            "  {:>6} {:>7} {:>14.3} {:>14.3} {:>12.1} {:>12.1} {:>10} {:>10}",
            n,
            ROUTE_TICKS,
            r1.ms_per_tick(),
            r0.ms_per_tick(),
            ratio,
            r1.phase.routing,
            r1.msg_copies_sent,
            r1.msg_delivered
        );
        println!(
            "         -> 消息组阶段 ms: routing={:.1} observe={:.1} perception={:.1} tactical={:.1} impact={:.1} decay={:.1}",
            r1.phase.routing,
            r1.phase.observe,
            r1.phase.perception,
            r1.phase.tactical,
            r1.phase.impact,
            r1.phase.decay
        );
        csv.write_run("B", &format!("N{n}-base"), &r0, cs0, "零消息基线");
        csv.write_run("B", &format!("N{n}-msg1"), &r1, cs1, "k=1 fanout=1");
    }
}

fn group_c(csv: &RawCsv) {
    print_run_header("EXPERIMENT C · 路由代价:fanout / 每主体消息数 / 到期积压");

    println!("  C1 fanout 扫描(N=500,k=1,{ROUTE_TICKS} tick):");
    for &fanout in &[1, 4, 8] {
        let mut w = build(
            500,
            MessageLoad { per_agent_per_tick: 1, fanout, delay: DelayMode::Spread },
        );
        let (r, cs, _) = run_checked(&mut w, ROUTE_TICKS);
        println!(
            "    fanout={fanout:>2}  ms/tick={:>9.3}  routing={:>9.1} ms  keys={:>7}  copies={:>7}  delivered={:>7}",
            r.ms_per_tick(),
            r.phase.routing,
            r.index_keys,
            r.msg_copies_sent,
            r.msg_delivered
        );
        csv.write_run("C", &format!("fanout-N500-f{fanout}"), &r, cs, "");
    }

    println!("  C2 每主体每 tick 消息数 k 扫描(fanout=1,{ROUTE_SWEEP_TICKS} tick):");
    for &n in &[500, 2000] {
        for &k in &[1, 4, 16] {
            let mut w = build(
                n,
                MessageLoad { per_agent_per_tick: k, fanout: 1, delay: DelayMode::Spread },
            );
            let (r, cs, _) = run_checked(&mut w, ROUTE_SWEEP_TICKS);
            println!(
                "    N={n:>5} k={k:>2}  ms/tick={:>9.3}  routing={:>9.1} ms  keys={:>7}  copies={:>8}  delivered={:>8}",
                r.ms_per_tick(),
                r.phase.routing,
                r.index_keys,
                r.msg_copies_sent,
                r.msg_delivered
            );
            csv.write_run("C", &format!("ksweep-N{n}-k{k}"), &r, cs, "");
        }
    }

    println!("  C3 到期积压(N={BACKLOG_AGENTS},k=1,fanout=1,{BACKLOG_TICKS} tick):");
    {
        let mut due = build(
            BACKLOG_AGENTS,
            MessageLoad { per_agent_per_tick: 1, fanout: 1, delay: DelayMode::Zero },
        );
        let (r, cs, _) = run_checked(&mut due, BACKLOG_TICKS);
        println!(
            "    delay=0    ms/tick={:>9.3}  routing={:>9.1} ms  keys={:>7}  copies={:>8}  delivered={:>8}",
            r.ms_per_tick(),
            r.phase.routing,
            r.index_keys,
            r.msg_copies_sent,
            r.msg_delivered
        );
        csv.write_run("C", &format!("backlog-due-N{BACKLOG_AGENTS}"), &r, cs, "大量已到期");
    }
    {
        let mut far = build(
            BACKLOG_AGENTS,
            MessageLoad { per_agent_per_tick: 1, fanout: 1, delay: DelayMode::Far(600) },
        );
        let (r, cs, _) = run_checked(&mut far, BACKLOG_TICKS);
        println!(
            "    delay=600  ms/tick={:>9.3}  routing={:>9.1} ms  keys={:>7}  copies={:>8}  delivered={:>8}",
            r.ms_per_tick(),
            r.phase.routing,
            r.index_keys,
            r.msg_copies_sent,
            r.msg_delivered
        );
        csv.write_run("C", &format!("backlog-pending-N{BACKLOG_AGENTS}"), &r, cs, "大量未到期,全程零投递");
    }
}

fn group_d(csv: &RawCsv) {
    print_run_header("EXPERIMENT D · 确定性:同种子重复运行,世界终态校验和逐位一致");
    let cases: [(&str, usize, MessageLoad, usize); 2] = [
        ("pure-action-N200-T100", 200, MessageLoad::none(), 100),
        (
            "msg-N100-k1-f2-T20",
            100,
            MessageLoad { per_agent_per_tick: 1, fanout: 2, delay: DelayMode::Spread },
            20,
        ),
    ];
    for (name, n, load, ticks) in cases {
        let mut w1 = build(n, load);
        let (r1, cs1, s1) = run_checked(&mut w1, ticks);
        let mut w2 = build(n, load);
        let (r2, cs2, s2) = run_checked(&mut w2, ticks);
        let counters_equal = r1.fact_end == r2.fact_end
            && r1.submitted_total == r2.submitted_total
            && r1.msg_delivered == r2.msg_delivered
            && r1.driver_calls == r2.driver_calls
            && r1.resolver_calls == r2.resolver_calls
            && r1.state_changed_facts == r2.state_changed_facts;
        let pass = cs1 == cs2 && counters_equal;
        println!(
            "  {name}: checksum1={cs1:016X} checksum2={cs2:016X} counters_equal={counters_equal} => {}",
            if pass { "PASS" } else { "FAIL" }
        );
        println!("    run1: {s1}");
        println!("    run2: {s2}");
        assert!(pass, "确定性校验失败:{name}");
        csv.write_run("D", &format!("{name}-run1"), &r1, cs1, "确定性双跑");
        csv.write_run("D", &format!("{name}-run2"), &r2, cs2, "确定性双跑");
    }
}

fn group_g(csv: &RawCsv) {
    print_run_header("EXPERIMENT G · 探索:N=10000 主体(纯动作负载)");

    // 先跑 200 tick,用实测 bytes/fact 投影 1000 tick 的常驻内存
    let mut w = build(EXPLORATORY_AGENTS, MessageLoad::none());
    let (r200, cs, _) = run_checked(&mut w, MAIN_TICKS);
    let facts200 = r200.fact_end - r200.fact_start;
    let bytes_per_fact = r200.alloc_live_bytes as f64 / facts200.max(1) as f64;
    println!(
        "  N=10000 T={MAIN_TICKS}: ms/tick={:.4} facts={facts200} live={:.1} MB bytes/fact={bytes_per_fact:.1}",
        r200.ms_per_tick(),
        mb(r200.alloc_live_bytes)
    );
    write_pertick(&format!("G-N{EXPLORATORY_AGENTS}-T{MAIN_TICKS}"), &r200.samples);
    csv.write_run("G", &format!("N{EXPLORATORY_AGENTS}-T{MAIN_TICKS}"), &r200, cs, "");

    let expected_facts = 2 * EXPLORATORY_AGENTS as u64 * LONG_TICKS as u64;
    let projected_live = (expected_facts as f64 * bytes_per_fact) as u64;
    println!(
        "  投影 T={LONG_TICKS}: 期望事实 {expected_facts} 条,live ≈ {:.1} MB(守卫 {:.0} MB)",
        mb(projected_live),
        mb(MAX_PROJECTED_LIVE_BYTES)
    );
    if projected_live > MAX_PROJECTED_LIVE_BYTES {
        let note = format!(
            "SKIPPED: 投影常驻内存 {:.1} MB 超过守卫 {:.0} MB(物理内存余量不足)",
            mb(projected_live),
            mb(MAX_PROJECTED_LIVE_BYTES)
        );
        println!("  {note} —— 记录原因,不静默跳过");
        csv.write_run(
            "G",
            &format!("N{EXPLORATORY_AGENTS}-T{LONG_TICKS}-SKIPPED"),
            &r200,
            0,
            &note,
        );
        return;
    }

    let mut wl = build(EXPLORATORY_AGENTS, MessageLoad::none());
    let started = Instant::now();
    let (rl, csl, _) = run_checked(&mut wl, LONG_TICKS);
    println!(
        "  N=10000 T={LONG_TICKS}: wall={:.1} s ms/tick={:.4} facts={} live={:.1} MB",
        dur_ms(started.elapsed()) / MS_PER_S,
        rl.ms_per_tick(),
        rl.fact_end - rl.fact_start,
        mb(rl.alloc_live_bytes)
    );
    print_buckets(&rl.samples);
    write_pertick(&format!("G-N{EXPLORATORY_AGENTS}-T{LONG_TICKS}"), &rl.samples);
    csv.write_run("G", &format!("N{EXPLORATORY_AGENTS}-T{LONG_TICKS}"), &rl, csl, "");
}

// ------------------------------------------------------------------
// main
// ------------------------------------------------------------------
fn main() {
    let args: Vec<String> = std::env::args().skip(1).collect();
    let mut want: BTreeSet<String> = BTreeSet::new();
    for a in &args {
        if let Some(g) = a.strip_prefix('-') {
            want.insert(g.to_ascii_lowercase());
        }
    }
    if want.is_empty() {
        for g in ["a", "b", "c", "d", "g"] {
            want.insert(g.into());
        }
    }
    let wants = |g: &str| want.contains(g);

    std::fs::create_dir_all("results").expect("无法创建 results/ 目录");
    // 每次全新运行清掉旧汇总,避免跨运行追加混淆(逐 tick 文件按名覆盖)。
    let _ = std::fs::remove_file("results/raw-summary.csv");
    let env_text = capture_env();
    std::fs::write("results/env.txt", &env_text).expect("无法写 env.txt");

    println!("rust-bench · ShadowEmpire.Sim 引擎内核(Rust 主实现)性能基线");
    for line in env_text.lines() {
        println!("  {line}");
    }
    println!("  groups={want:?}");

    let csv = RawCsv::new(std::path::PathBuf::from("results/raw-summary.csv"));

    // ---------------- 预热(AOT 无 JIT;暖缓存 / 分配器 / 分支预测)----------------
    println!("\n[warmup] 缓存 + 分配器预热(丢弃,不入任何读数)");
    let warm_started = Instant::now();
    for &n in &SIZES {
        let step_started = Instant::now();
        let mut w = build(n, MessageLoad::none());
        let r = w.run(WARMUP_TICKS, false).expect("预热失败");
        println!(
            "  warm N={n} ok  build+run {:.0} ms (ms/tick={:.4})",
            dur_ms(step_started.elapsed()),
            r.ms_per_tick()
        );
    }
    {
        let step_started = Instant::now();
        let mut wr = build(
            ROUTER_WARM_AGENTS,
            MessageLoad { per_agent_per_tick: ROUTER_WARM_K, fanout: 1, delay: DelayMode::Spread },
        );
        wr.run(ROUTER_WARM_TICKS, false).expect("路由预热失败");
        println!(
            "  warm router N={ROUTER_WARM_AGENTS} k={ROUTER_WARM_K} ok  {:.0} ms",
            dur_ms(step_started.elapsed())
        );
    }
    println!("  warmup 用时 {:.0} ms", dur_ms(warm_started.elapsed()));

    let all_started = Instant::now();
    if wants("a") {
        group_a(&csv);
    }
    if wants("b") {
        group_b(&csv);
    }
    if wants("c") {
        group_c(&csv);
    }
    if wants("d") {
        group_d(&csv);
    }
    if wants("g") {
        group_g(&csv);
    }

    println!(
        "\n全部完成,总用时 {:.1} s。原始数据见 results/。",
        dur_ms(all_started.elapsed()) / MS_PER_S
    );
}

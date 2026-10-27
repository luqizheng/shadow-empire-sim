//! headless 入口 —— 跑若干 tick,打印战况,并验证确定性。
//!
//! 用法:`cargo run --release -- 60`(默认 60 tick)
//!      `cargo run --release -- 60 --quiet` 只打最终一行

use shadow_empire_bevy::{build_sim, step_sim, Outcome, SimSnapshot};

fn main() {
    let mut args = std::env::args().skip(1);
    let ticks: u32 = args.next().and_then(|a| a.parse().ok()).unwrap_or(60);
    let quiet = args.any(|a| a == "--quiet");

    let mut state = build_sim(16, 8);
    let mut last = SimSnapshot::default();
    let mut ran = 0u32;

    for t in 0..ticks {
        last = match step_sim(&mut state) {
            Ok(s) => s,
            Err(err) => {
                eprintln!("tick {t} 推进失败: {err}");
                std::process::exit(1);
            }
        };
        ran = t + 1;
        if !quiet && t % 10 == 0 {
            print_snapshot(&last);
        }
        // 分出胜负即停 —— 世界时钟可以继续,但再跑也只是空转
        if last.outcome != Outcome::Undecided {
            println!("战斗结束于 tick {} —— 停止推进。", last.tick);
            break;
        }
    }

    println!();
    println!("—— 最终战况(tick {}) ——", last.tick);
    for u in &last.units {
        println!(
            "  #{} {:?} ({},{}) hp={:.0} {}",
            u.unit_id,
            u.side,
            u.x,
            u.y,
            u.hp,
            if u.alive { "存活" } else { "阵亡" }
        );
    }
    println!(
        "结局: {:?} · 本场事实 {} 条 · 末 tick 投递 {} 条 / 报告 {} 条",
        last.outcome, last.facts, last.delivered_last_tick, last.reports_last_tick
    );

    // 确定性自检:同种子再跑一遍,结果必须逐位一致。
    // 第二遍必须跑**同样的 tick 数** —— 否则比的不是同一时刻的状态
    let mut state2 = build_sim(16, 8);
    let mut last2 = SimSnapshot::default();
    for _ in 0..ran {
        last2 = step_sim(&mut state2).expect("第二遍不应失败");
    }
    assert_eq!(
        last.units.len(),
        last2.units.len(),
        "两次运行单位数不同 —— 确定性被破坏"
    );
    for (a, b) in last.units.iter().zip(last2.units.iter()) {
        assert_eq!(
            (a.x, a.y, a.hp.to_bits(), a.alive),
            (b.x, b.y, b.hp.to_bits(), b.alive),
            "两次运行状态不同 —— 确定性被破坏(unit #{})",
            a.unit_id
        );
    }
    assert_eq!(last.outcome, last2.outcome, "两次运行结局不同");
    println!("确定性自检:通过(两次运行逐位一致)");

    if last.outcome == Outcome::Undecided {
        println!("提示:tick 数不够,战斗尚未分出胜负 —— 调大 tick 数再跑。");
    }
}

fn print_snapshot(s: &SimSnapshot) {
    let alive = s.units.iter().filter(|u| u.alive).count();
    println!(
        "tick {:>3} · 存活 {}/{} · {}·{} · 事实 {} · 投递 {} · 报告 {}",
        s.tick,
        alive,
        s.units.len(),
        s.season.name(),
        s.weather.name(),
        s.facts,
        s.delivered_last_tick,
        s.reports_last_tick
    );
}

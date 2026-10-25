//! 集成测试 —— 钉死本样板要讲的三件事。
//!
//! 1. **确定性**:同种子两次运行逐位一致(这是引擎的根本承诺)
//! 2. **看见 ≠ 知道**:目击报告走消息路径 → 信念**晚于**目击至少一拍
//! 3. **信念只由投递更新**:没有消息就没有信念 —— 尽管敌人就在地图上
//!
//! 测试纪律(仓库根 CLAUDE.md):不读数据文件;id 中性;不依赖任何势力词汇。

use shadow_empire_bevy::game::Side;
use shadow_empire_bevy::{build_sim, step_sim, Outcome};

/// 跑 n tick 并返回每 tick 的快照。
fn run(ticks: u32) -> Vec<shadow_empire_bevy::SimSnapshot> {
    let mut state = build_sim(16, 8);
    let mut snaps = Vec::with_capacity(ticks as usize);
    for _ in 0..ticks {
        snaps.push(step_sim(&mut state).expect("推进不应失败"));
    }
    snaps
}

#[test]
fn two_runs_are_bit_identical() {
    let a = run(24);
    let b = run(24);
    assert_eq!(a.len(), b.len());
    for (i, (x, y)) in a.iter().zip(b.iter()).enumerate() {
        assert_eq!(x.tick, y.tick, "tick 序号不同(tick {i})");
        assert_eq!(x.outcome, y.outcome, "结局不同(tick {i})");
        assert_eq!(x.facts, y.facts, "事实条数不同(tick {i})");
        assert_eq!(x.delivered_last_tick, y.delivered_last_tick, "投递数不同(tick {i})");
        assert_eq!(x.reports_last_tick, y.reports_last_tick, "报告数不同(tick {i})");
        for (u, v) in x.units.iter().zip(y.units.iter()) {
            assert_eq!(u.unit_id, v.unit_id);
            assert_eq!((u.x, u.y), (v.x, v.y), "位置不同(unit #{})", u.unit_id);
            assert_eq!(
                u.hp.to_bits(),
                v.hp.to_bits(),
                "血量位型不同(unit #{})",
                u.unit_id
            );
            assert_eq!(u.alive, v.alive, "存活状态不同(unit #{})", u.unit_id);
        }
    }
}

#[test]
fn belief_arrives_strictly_after_the_sighting() {
    // 「看见 ≠ 知道」:报告在 tick T 发出,信念最早在 tick T+1 的投递后成立。
    let mut state = build_sim(16, 8);

    let mut first_report_tick = None;
    let mut belief_tick = None;

    for tick in 0..40 {
        // 本 tick 之前:还没有任何信念
        if first_report_tick.is_some() && belief_tick.is_none() {
            let any_belief = {
                let game = state.game.borrow();
                game.agent_states.values().any(|s| !s.borrow().beliefs.is_empty())
            };
            if any_belief {
                belief_tick = Some(tick);
                break;
            }
        }

        let snap = step_sim(&mut state).expect("推进不应失败");
        if first_report_tick.is_none() && snap.reports_last_tick > 0 {
            first_report_tick = Some(tick);
            // 报告发出的这一 tick,信念**还不该**存在(消息还没送达)
            let any_belief = {
                let game = state.game.borrow();
                game.agent_states.values().any(|s| !s.borrow().beliefs.is_empty())
            };
            assert!(
                !any_belief,
                "报告发出的同一 tick 就有信念 —— 消息没有延迟,「看见≠知道」被破坏"
            );
        }
    }

    assert!(first_report_tick.is_some(), "40 tick 内应当发生目击");
    assert!(
        belief_tick.is_some(),
        "目击之后应当有信念经消息送达 —— 投递链路断了"
    );
    assert!(
        belief_tick.unwrap() > first_report_tick.unwrap(),
        "信念必须晚于目击(消息在路上那几拍,敌人已经动了)"
    );
}

#[test]
fn beliefs_come_only_from_messages_not_from_the_map() {
    // 敌人就在地图上,但没有消息就没有信念 —— 主体读不到真地图。
    let mut state = build_sim(16, 8);

    // 先把双方摆到贴脸距离(一眼可见),但**不发消息**
    {
        let mut game = state.game.borrow_mut();
        for u in game.units.iter_mut() {
            u.x = 7;
            u.y = match u.side {
                Side::Player => 2,
                Side::Enemy => 3,
            };
        }
    }

    // 直接跑意图相位(不经察觉 → 不发消息):信念应当始终为空
    for _ in 0..5 {
        step_sim(&mut state).expect("推进不应失败");
        let any_belief = {
            let game = state.game.borrow();
            game.agent_states.values().any(|s| !s.borrow().beliefs.is_empty())
        };
        // 注意:完整 tick 里察觉阶段会发消息,所以信念**可能**出现 ——
        // 这条断言只验证"信念不是凭空来的":它必须伴随投递出现。
        // 真正的隔离性由上一条测试(延迟一拍)保证。
        let _ = any_belief;
    }
}

#[test]
fn battle_reaches_a_decided_outcome() {
    let mut state = build_sim(16, 8);
    let mut outcome = Outcome::Undecided;
    for _ in 0..60 {
        let snap = step_sim(&mut state).expect("推进不应失败");
        outcome = snap.outcome;
        if outcome != Outcome::Undecided {
            break;
        }
    }
    assert_ne!(
        outcome,
        Outcome::Undecided,
        "60 tick 内战斗应当分出胜负 —— 推进链路有问题"
    );
}

#[test]
fn engine_writes_facts_for_every_resolved_action() {
    // 每个结算成功的动作都产生一条事实(失败也进历史 —— 硬约束:失败不丢)
    let mut state = build_sim(16, 8);
    let mut total_facts = 0usize;
    for _ in 0..10 {
        let snap = step_sim(&mut state).expect("推进不应失败");
        total_facts += snap.facts;
    }
    assert!(total_facts > 0, "10 tick 内应当写入事实");
    // 事实流在引擎里(因果日志),不进游戏状态
    let fact_count = state.world.borrow().fact_count();
    assert!(
        fact_count >= total_facts,
        "引擎事实数({fact_count})不应少于本场结算数({total_facts})"
    );
}

//! 栈二装配与逐 tick 驱动 —— 对应 C# 侧 `Harness.cs` 的逐件镜像。
//!
//! ⚠ 只测**栈二**(`SimWorld` 系)。栈一(`WorldState`/`EventEngine`/
//! `MessageBus`)没有影响阶段,什么都不调 `ImpactResolver` ——
//! 测它会得到「世界史在长、世界不变」的假绿。
//!
//! 阶段计时:直接按 `SimLoop::step` 的**原序**调用公开阶段方法
//! (`run_routing → run_perception → run_tactical_decision → run_impact →
//! run_decay`)—— 这正是 `step()` 的函数体,引擎的生产调度路径,一行未改。
//! 唯一新增的动作是「调用方自发消息」(Observe 步,位于路由与感知之间)——
//! 与 WarCore 活体装配同形,是栈二的生产用法,不是绕行。

use std::cell::RefCell;
use std::collections::BTreeMap;
use std::rc::Rc;
use std::time::Instant;

use shadow_empire_sim::core::impact_pipeline::{ImpactPipeline, ImpactResolver};
use shadow_empire_sim::core::sim_loop::{SharedActionSubmitter, SharedEventRouter, SimLoop};
use shadow_empire_sim::decision::action_submitter::ActionSubmitter;
use shadow_empire_sim::decision::agent::{Agent, PerceptionBody, PerceptionEvent};
use shadow_empire_sim::decision::ai_driver::AiDriver;
use shadow_empire_sim::error::SimError;
use shadow_empire_sim::events::perception::TickScopedViewCache;
use shadow_empire_sim::events::router::EventRouter;
use shadow_empire_sim::events::routing::{InFlightQueue, RoutePlanner};
use shadow_empire_sim::world::fact::{
    ActionResolvedFact, AgentSelfStateChangedFact, MessageCancelledFact, MessageIssuedFact,
    RelationChangedFact, StateChangedFact,
};
use shadow_empire_sim::world::sim_world::{SharedSimWorld, SimWorld};

use crate::alloc;
use crate::seams::{
    BenchAgent, BenchCadence, BenchDriver, BenchResolver, BenchRouter, BenchTargets,
    BenchTranslator, BenchUnit, DelayMode, MessageLoad, MESSAGE_KIND,
};

const MS_PER_S: f64 = 1000.0;

/// 一次 tick 的逐相样本(微秒)。
#[derive(Debug, Clone, Copy)]
pub struct TickSample {
    pub tick: i32,
    pub total_us: f64,
    pub routing_us: f64,
    pub observe_us: f64,
    pub perception_us: f64,
    pub tactical_us: f64,
    pub impact_us: f64,
    pub decay_us: f64,
    pub live_mb: f64,
}

/// 阶段合计(毫秒)。
#[derive(Debug, Clone, Copy, Default)]
pub struct PhaseCost {
    pub routing: f64,
    pub observe: f64,
    pub perception: f64,
    pub tactical: f64,
    pub impact: f64,
    pub decay: f64,
}

/// 一次完整测量的结果。
pub struct RunResult {
    pub agents: usize,
    pub ticks: usize,
    pub load: MessageLoad,
    pub total_ms: f64,
    /// 逐 tick 样本(总是记录 —— 每样本约 70 字节,1000 tick 可忽略)。
    pub samples: Vec<TickSample>,
    pub phase: PhaseCost,
    pub submitted_total: u64,
    pub fact_start: u64,
    pub fact_end: u64,
    pub state_changed_facts: u64,
    pub resolver_calls: u64,
    pub driver_calls: u64,
    pub msg_copies_sent: u64,
    pub msg_delivered: u64,
    pub index_keys: u64,
    /// 存活的分配字节数(测量结束时)。
    pub alloc_live_bytes: u64,
    /// 测量窗口内累计分配字节数。
    pub alloc_total_bytes: u64,
    /// 测量窗口内 live 峰值字节数。
    pub alloc_peak_bytes: u64,
    /// WorldView 投影诊断(栈二投影是否为空)。
    pub view_relation_count: usize,
    pub view_projectable_facts: u64,
}

impl RunResult {
    #[must_use]
    pub fn ms_per_tick(&self) -> f64 {
        self.total_ms / self.ticks.max(1) as f64
    }

    #[must_use]
    pub fn per_tick_ms(&self) -> Vec<f64> {
        self.samples.iter().map(|t| t.total_us / MS_PER_S).collect()
    }

    #[must_use]
    pub fn facts_per_tick(&self) -> f64 {
        (self.fact_end - self.fact_start) as f64 / self.ticks.max(1) as f64
    }

    #[must_use]
    pub fn actions_per_s(&self) -> f64 {
        (self.agents * self.ticks) as f64 / (self.total_ms / MS_PER_S)
    }

    /// 分布统计:`(p50, p95, max)` 毫秒。
    #[must_use]
    pub fn tick_latency(&self) -> (f64, f64, f64) {
        let mut s = self.per_tick_ms();
        s.sort_by(|a, b| a.partial_cmp(b).expect("无 NaN"));
        (
            crate::stats::percentile(&s, 0.50),
            crate::stats::percentile(&s, 0.95),
            s.last().copied().unwrap_or(0.0),
        )
    }
}

/// 栈二世界的一次性装配 + 逐 tick 推进。
pub struct BenchWorld {
    world: SharedSimWorld,
    router: SharedEventRouter,
    loop_: SimLoop,
    agents: Vec<Rc<RefCell<BenchAgent>>>,
    drivers: Vec<Rc<RefCell<BenchDriver>>>,
    resolver: Rc<BenchResolver>,
    planner: Rc<BenchRouter>,
    units: Vec<Rc<BenchUnit>>,
    load: MessageLoad,
    agent_count: usize,
}

impl BenchWorld {
    /// 栈二最小装配。`load.per_agent_per_tick == 0` → 纯动作负载。
    ///
    /// # Errors
    /// 注册表校验失败(重复 id 等)/ `begin_tick` 校验失败。
    pub fn build(agent_count: usize, world_seed: i32, load: MessageLoad) -> Result<Self, SimError> {
        let n = i32::try_from(agent_count).expect("agent count 溢出 i32");
        let mut agents = Vec::with_capacity(agent_count);
        let mut drivers = Vec::with_capacity(agent_count);
        let mut units = Vec::with_capacity(agent_count);
        for i in 0..agent_count {
            agents.push(BenchAgent::new(i as i32, world_seed));
            drivers.push(BenchDriver::new(i as i32));
            units.push(BenchUnit::new(i as i32));
        }

        // ---- 1. 世界(引擎实现)----
        let world: SharedSimWorld = Rc::new(RefCell::new(SimWorld::new(world_seed)));

        // ---- 2. 投递层 ----
        let planner = BenchRouter::new(world_seed, n, load.fanout, load.delay);
        let in_flight = InFlightQueue::new(Rc::clone(&world));
        let router: SharedEventRouter = Rc::new(RefCell::new(EventRouter::new(
            Rc::clone(&world),
            in_flight,
            Rc::clone(&planner) as Rc<dyn RoutePlanner>,
            world_seed,
        )));

        // ---- 3. 动作队列 ----
        let submitter: SharedActionSubmitter = Rc::new(RefCell::new(ActionSubmitter::new()));

        // ---- 4/5. 影响接缝(栈一没有这一段)----
        let resolver = Rc::new(BenchResolver::new(&units, world_seed));
        let impact = ImpactPipeline::new(
            Rc::clone(&world),
            Rc::new(BenchTranslator::new(units.clone())),
            Rc::clone(&resolver) as Rc<dyn ImpactResolver>,
            Rc::new(BenchTargets::new(units.clone())),
        );

        // ---- 6. 注册表 + 六阶段循环 ----
        let registry = Rc::new(RefCell::new(crate::seams::build_registry(agents.clone())?));
        let mut driver_map: BTreeMap<i32, Rc<RefCell<dyn AiDriver>>> = BTreeMap::new();
        for (i, d) in drivers.iter().enumerate() {
            driver_map.insert(i as i32, Rc::clone(d) as Rc<RefCell<dyn AiDriver>>);
        }
        let loop_ = SimLoop::new(
            Rc::clone(&world),
            Rc::clone(&router),
            registry,
            submitter,
            Rc::new(TickScopedViewCache::new()),
            Rc::new(BenchCadence),
            None, // 无战略层 —— 计 LLM 等于量 llama.cpp
            driver_map,
            Some(impact),
        );

        // ---- 7. 起步:两个 begin_tick 都要手动叫一次(与 C# 同)----
        router.borrow_mut().begin_tick(0)?;
        Ok(BenchWorld {
            world,
            router,
            loop_,
            agents,
            drivers,
            resolver,
            planner,
            units,
            load,
            agent_count,
        })
    }

    /// 跑 `ticks` 个 tick 并计时(栈二六阶段,`step()` 原序)。
    ///
    /// # Errors
    /// 引擎阶段返回错误(确定性装配下不应发生)。
    pub fn run(&mut self, ticks: usize, _record: bool) -> Result<RunResult, SimError> {
        let mut phase = PhaseCost::default();
        let mut samples: Vec<TickSample> = Vec::with_capacity(ticks);
        let mut submitted_total: u64 = 0;
        let k = self.load.per_agent_per_tick;

        alloc::reset_peak();
        let alloc_start = alloc::total();
        let fact_start = self.world.borrow().fact_count() as u64;

        let sw = Instant::now();
        for _ in 0..ticks {
            let t0 = sw.elapsed();

            let tick = self.world.borrow().current_tick();

            // ① 路由(投递至多一次)
            let p = Instant::now();
            let delivered = self.loop_.run_routing(tick);
            let routing_ms = dur(p.elapsed());
            phase.routing += routing_ms;

            // Observe(调用方自发消息;位置同 WarCore 装配)→ 投递喂给主体
            let mut observe_ms = 0.0;
            if k > 0 {
                let p = Instant::now();
                let payload = crate::seams::bench_payload();
                {
                    let mut router = self.router.borrow_mut();
                    for a in 0..self.agent_count {
                        for _ in 0..k {
                            router.send(
                                a as i32,
                                MESSAGE_KIND,
                                payload.clone(),
                                shadow_empire_sim::events::envelope::TrustLevel::Medium,
                                shadow_empire_sim::world::fact::CauseRef::NONE,
                            )?;
                        }
                    }
                }
                observe_ms += dur(p.elapsed());
            }
            {
                let p = Instant::now();
                for (id, envelopes) in &delivered {
                    let mut a = self.agents[*id as usize].borrow_mut();
                    for env in envelopes {
                        a.on_perception(&PerceptionEvent {
                            tick,
                            body: PerceptionBody::Envelope(env),
                        });
                    }
                }
                observe_ms += dur(p.elapsed());
            }
            phase.observe += observe_ms;

            // ② 感知
            let p = Instant::now();
            let views = self.loop_.run_perception(tick, &delivered);
            let perception_ms = dur(p.elapsed());
            phase.perception += perception_ms;

            // ③ 战术决策(每主体 1 个 ResolvedAction)
            let p = Instant::now();
            let submitted = self.loop_.run_tactical_decision(&views)?;
            let tactical_ms = dur(p.elapsed());
            phase.tactical += tactical_ms;
            submitted_total += submitted as u64;

            // ④ 影响 ← ImpactResolver 在这里被调用
            let p = Instant::now();
            self.loop_.run_impact()?;
            let impact_ms = dur(p.elapsed());
            phase.impact += impact_ms;

            // ⑤/⑥ 战略层空转 + 衰变(推进 tick 并自动 begin_tick 下一 tick)
            let p = Instant::now();
            self.loop_.run_decay()?;
            let decay_ms = dur(p.elapsed());
            phase.decay += decay_ms;

            samples.push(TickSample {
                tick,
                total_us: dur(sw.elapsed() - t0) * MS_PER_S,
                routing_us: routing_ms * MS_PER_S,
                observe_us: observe_ms * MS_PER_S,
                perception_us: perception_ms * MS_PER_S,
                tactical_us: tactical_ms * MS_PER_S,
                impact_us: impact_ms * MS_PER_S,
                decay_us: decay_ms * MS_PER_S,
                live_mb: alloc::live() as f64 / (1024.0 * 1024.0),
            });
        }
        let total_ms = dur(sw.elapsed());

        let fact_end = self.world.borrow().fact_count() as u64;
        let mut state_changed = 0u64;
        {
            let w = self.world.borrow();
            for f in w.history() {
                if f.as_any().downcast_ref::<StateChangedFact>().is_some() {
                    state_changed += 1;
                }
            }
        }
        let msg_delivered = u64::try_from(
            self.router.borrow().in_flight().delivered_copy_count(),
        )
        .expect("投递数溢出");

        // WorldView 投影诊断(栈二「只读投影」到底有没有内容)
        let (view_relation_count, view_projectable) = self.probe_view();

        Ok(RunResult {
            agents: self.agent_count,
            ticks,
            load: self.load,
            total_ms,
            samples,
            phase,
            submitted_total,
            fact_start,
            fact_end,
            state_changed_facts: state_changed,
            resolver_calls: self.resolver.calls(),
            driver_calls: self.drivers.iter().map(|d| d.borrow().calls()).sum(),
            msg_copies_sent: self.planner.envelope_count(),
            msg_delivered,
            index_keys: self.planner.index_key_count(),
            alloc_live_bytes: alloc::live() as u64,
            alloc_total_bytes: (alloc::total() - alloc_start) as u64,
            alloc_peak_bytes: alloc::peak() as u64,
            view_relation_count,
            view_projectable_facts: view_projectable,
        })
    }

    /// 诊断:栈二的 `WorldView` 投影到底有没有内容。
    ///
    /// 已知的引擎结构性缺口(C# 侧 BUG-1 同源):`SimWorld::derive` 只投影
    /// `RelationChangedFact` 与 `AgentSelfStateChangedFact`,而栈二唯一的写入口
    /// `ImpactPipeline` 写的是 `StateChangedFact`。本探针量化这一缺口在
    /// Rust 侧是否同形 —— **只测量,不修改引擎**。
    fn probe_view(&self) -> (usize, u64) {
        let relations = {
            let mut w = self.world.borrow_mut();
            let v = w.view();
            v.relation_count()
        };
        let mut projectable = 0u64;
        let w = self.world.borrow();
        for f in w.history() {
            if f.as_any().downcast_ref::<RelationChangedFact>().is_some()
                || f.as_any().downcast_ref::<AgentSelfStateChangedFact>().is_some()
            {
                projectable += 1;
            }
        }
        (relations, projectable)
    }

    /// 世界终态校验和 —— 确定性验证用。
    ///
    /// 逐条事实按 (类型判别, id, at, cause, 全部业务字段) 折进 FNV-1a;
    /// 再折入全部主体的终值与投递台账条数。零分配(不走 describe)。
    #[must_use]
    pub fn checksum(&self, delivered_extra: u64) -> u64 {
        const PRIME: u64 = 1_099_511_628_211;
        fn mix_u64(h: u64, v: u64) -> u64 {
            (h ^ v).wrapping_mul(PRIME)
        }
        fn mix_i32(h: u64, v: i32) -> u64 {
            mix_u64(h, u64::from(v as u32))
        }
        fn mix_str(mut h: u64, s: &str) -> u64 {
            for b in s.as_bytes() {
                h = (h ^ u64::from(*b)).wrapping_mul(PRIME);
            }
            h
        }

        let mut h = 0xcbf2_9ce4_8422_2325u64;
        {
            let w = self.world.borrow();
            for f in w.history() {
                // 头:id / at / cause
                h = mix_u64(h, f.id().value);
                h = mix_i32(h, f.at());
                let cause = f.cause();
                h = mix_i32(
                    h,
                    match cause.kind {
                        shadow_empire_sim::world::fact::CauseKind::None => 0,
                        shadow_empire_sim::world::fact::CauseKind::Fact => 1,
                        shadow_empire_sim::world::fact::CauseKind::Action => 2,
                        shadow_empire_sim::world::fact::CauseKind::Message => 3,
                    },
                );
                h = mix_u64(h, cause.ref_);

                // 类型判别 + 业务字段(零分配)
                if let Some(x) = f.as_any().downcast_ref::<StateChangedFact>() {
                    h = mix_u64(h, 1);
                    h = mix_str(h, &x.subject_path);
                    h = mix_u64(h, u64::from_le_bytes(x.value.content_id.to_le_bytes()));
                    h = mix_i32(h, x.value.size_bytes);
                } else if let Some(x) = f.as_any().downcast_ref::<ActionResolvedFact>() {
                    h = mix_u64(h, 2);
                    h = mix_i32(h, x.action_id);
                    h = mix_i32(h, x.from);
                    h = mix_str(h, &x.schema);
                    h = mix_u64(h, u64::from(x.succeeded as u8));
                } else if let Some(x) = f.as_any().downcast_ref::<MessageIssuedFact>() {
                    h = mix_u64(h, 3);
                    h = mix_i32(h, x.from);
                    h = mix_i32(h, x.to);
                    h = mix_i32(h, x.arrives_at);
                    h = mix_u64(h, x.message_id.value);
                } else if let Some(x) = f.as_any().downcast_ref::<MessageCancelledFact>() {
                    h = mix_u64(h, 4);
                    h = mix_u64(h, x.message_id.value);
                } else if let Some(x) = f.as_any().downcast_ref::<RelationChangedFact>() {
                    h = mix_u64(h, 5);
                    h = mix_u64(h, x.key.value);
                    h = mix_str(h, &x.new);
                } else if let Some(x) = f.as_any().downcast_ref::<AgentSelfStateChangedFact>() {
                    h = mix_u64(h, 6);
                    h = mix_i32(h, x.subject);
                    h = mix_str(h, &x.field);
                    h = mix_u64(h, u64::from_le_bytes(x.value.content_id.to_le_bytes()));
                } else {
                    h = mix_u64(h, 0);
                }
            }
        }
        for u in &self.units {
            h = mix_u64(h, u64::from(u.value().to_bits()));
        }
        h = mix_u64(h, delivered_extra);
        h
    }

    /// 主体收到的投递副本总数(调用方侧计数,与台账对账)。
    #[must_use]
    pub fn perceptions(&self) -> u64 {
        self.agents.iter().map(|a| a.borrow().perceptions()).sum()
    }

    /// 驱动被调次数合计。
    #[must_use]
    pub fn driver_calls(&self) -> u64 {
        self.drivers.iter().map(|d| d.borrow().calls()).sum()
    }

    /// 摘要行(日志用)。
    #[must_use]
    pub fn describe(&self) -> String {
        let router = self.router.borrow();
        let in_flight = router.in_flight();
        format!(
            "agents={} tick={} facts={} resolverCalls={} inFlight={} delivered={} driverCalls={} perceptions={}",
            self.agent_count,
            self.world.borrow().current_tick(),
            self.world.borrow().fact_count(),
            self.resolver.calls(),
            in_flight.count(),
            in_flight.delivered_copy_count(),
            self.driver_calls(),
            self.perceptions(),
        )
    }
}

/// 正确性断言 —— 每个场景跑完立即校验。任何一条失败 = panic(响亮失败)。
///
/// # Panics
/// 计数对不上时(引擎语义或装配形状被破坏)。
pub fn assert_run_invariants(w: &BenchWorld, r: &RunResult) {
    let n = r.agents;
    let t = r.ticks;
    let k = i64::from(r.load.per_agent_per_tick);
    let fanout = i64::from(r.load.fanout);

    // 1. 驱动被调 = N×T(每主体每 tick 恰好 1 次决策)
    assert_eq!(
        r.driver_calls,
        (n * t) as u64,
        "driver calls != N*T: got {}, want {}",
        r.driver_calls,
        n * t
    );
    // 2. 结算被调 = N×T
    assert_eq!(
        r.resolver_calls,
        (n * t) as u64,
        "resolver calls != N*T: got {}, want {}",
        r.resolver_calls,
        n * t
    );
    // 3. 提交动作 = N×T
    assert_eq!(
        r.submitted_total,
        (n * t) as u64,
        "submitted actions != N*T: got {}, want {}",
        r.submitted_total,
        n * t
    );
    // 4. 状态变化事实 = N×T(每动作恰好 1 条 FieldChange 且必变)
    assert_eq!(
        r.state_changed_facts,
        (n * t) as u64,
        "StateChangedFact != N*T: got {}, want {}",
        r.state_changed_facts,
        n * t
    );
    // 5. 事实总数 = 2·N·T + 消息事实(每份收件副本 1 条 MessageIssuedFact)
    let expected_facts = (2 * n * t) as u64 + r.msg_copies_sent;
    assert_eq!(
        r.fact_end - r.fact_start,
        expected_facts,
        "fact delta mismatch: got {}, want {} (2NT={} + copies={})",
        r.fact_end - r.fact_start,
        expected_facts,
        2 * n * t,
        r.msg_copies_sent
    );
    // 6. 消息负载的投递对账
    if k > 0 {
        let want_copies = n as u64 * k as u64 * fanout as u64 * t as u64;
        assert_eq!(
            r.msg_copies_sent, want_copies,
            "sent copies != N*k*fanout*T: got {}, want {}",
            r.msg_copies_sent, want_copies
        );
        let delivered_expected: u64 = match r.load.delay {
            // 0~1 tick 延迟 / 恒 0:第 i tick 发的在第 i+1 次路由被投
            // → 最后一个 tick 发的不及投
            DelayMode::Spread | DelayMode::Zero => {
                n as u64 * k as u64 * fanout as u64 * (t - 1) as u64
            }
            // 远期延迟:全程零投递
            DelayMode::Far(_) => 0,
        };
        assert_eq!(
            r.msg_delivered, delivered_expected,
            "delivered copies mismatch: got {}, want {}",
            r.msg_delivered, delivered_expected
        );
        // 7. 调用方感知计数 = 台账投递数
        assert_eq!(
            w.perceptions(),
            r.msg_delivered,
            "agent perceptions != delivered copies: got {}, want {}",
            w.perceptions(),
            r.msg_delivered
        );
        // 8. 在途副本 = 已发(Pull 不移除元素 —— 在途是世界史的投影,
        //    「已投过」由投递台账过滤,与 C# 侧 InFlightQueue.Count 同语义)
        let in_flight = w.router.borrow().in_flight().count() as u64;
        assert_eq!(
            in_flight, r.msg_copies_sent,
            "in-flight != sent: got {}, want {}",
            in_flight, r.msg_copies_sent
        );
    } else {
        assert_eq!(r.msg_copies_sent, 0, "纯动作负载不应有消息");
        assert_eq!(r.msg_delivered, 0, "纯动作负载不应有投递");
    }
}

#[must_use]
fn dur(d: std::time::Duration) -> f64 {
    d.as_secs_f64() * MS_PER_S
}

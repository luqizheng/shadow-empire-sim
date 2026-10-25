//! `ImpactPipeline.cs` 移植 —— Impact 阶段桥接层(栈二)。
//!
//! 本文件不重新定义 `ImpactResolver` / `ImpactEvent` / `ImpactResult` ——
//! 那些都是引擎既有契约。本文件只做一件事:**把动作队列接到既有接缝上,
//! 并把结果写回事实流**。
//!
//! 关键不变量:
//!   1. 引擎不提供 ImpactResolver 默认实现 —— 必须注入(硬约束 4/5)。
//!   2. 决定与影响分离:动作先全部入队,Impact 阶段统一结算(ADR-0012 D1)。
//!   3. 每个动作无论成败都产生一条 ActionResolvedFact —— 失败也进历史。
//!   4. 结算顺序稳定:(seq asc, agentId asc, schema ordinal)(硬约束 6)。
//!   5. 目标解析失败 → 动作标失败,不中断整批结算(一个坏动作不该拖垮全批)。

use std::rc::Rc;

use crate::compat::ordinal_cmp;
use crate::core::impact_types::{ImpactEvent, ImpactResult};
use crate::core::target::TargetHandle;
use crate::decision::action_submitter::ResolvedAction;
use crate::error::SimError;
use crate::world::fact::{ActionResolvedFact, CauseRef, FactHandle, StateChangedFact};
use crate::world::sim_world::{SharedSimWorld, WorldView};

/// 动作 → `ImpactEvent` 的翻译接缝。
///
/// 为什么需要它:`ResolvedAction.payload` 是**引擎不解析**的字符串载荷
/// (硬约束:引擎不认游戏概念)。但 `ImpactResolver` 要的是 `ImpactEvent`。
/// 中间的翻译是**游戏知识**("declare_war" 该变成哪个 TargetId + 什么 Intensity),
/// 所以必须由调用方提供。
///
/// 返回 `None` = 该动作不进入 Impact 结算(如纯 UI 操作 / 本地决策)。
/// `Err` = 翻译器报错 → 该动作标失败但不中断整批
/// (C# 用 try/catch 包住 Translate;Rust 侧错误走类型,语义等价 —— 差异表 #11)。
pub trait ActionTranslator {
    fn translate(
        &self,
        action: &ResolvedAction,
        view: &WorldView,
    ) -> Result<Option<ImpactEvent>, String>;
}

/// 主体 id → `TargetHandle` 的解析接缝。
///
/// `ImpactResolver::apply_impact` 要 `TargetHandle`,而动作里只有
/// `int AgentId`。int → target 的映射由调用方决定。
pub trait TargetLookup {
    /// 按 id 取目标;不存在返回 `None`(动作将标失败)。
    fn get(&self, agent_id: i32) -> Option<TargetHandle>;
}

/// 动作数值核算与**成败判定**契约(引擎侧只定义接口,不提供判定)。
///
/// 为什么存在这条接缝(用户 2026-09-25 拍板):「**事件是否成功,应该由
/// 实际游戏层决定,因为数值核算应该有真正的游戏实现机制决定**」。
///
/// 职责划分:
///   * **引擎**:只提供管道(什么时候结算、结算结果怎么入世界史、
///     因果链怎么连)+ 本契约 + `ImpactResult` 数据形状。
///   * **游戏层**:决定"这个动作成不成功""数值怎么变"。
///
/// `Err` = 结算器报错 → 该动作标失败但不中断整批
/// (C# try/catch ApplyImpact;Rust 错误走类型 —— 差异表 #11)。
pub trait ImpactResolver {
    /// 结算一次冲击,产出净结果与**成败判定**。
    ///
    /// `target` 承受冲击的实体当前状态;调用方若需读取自己状态对象的
    /// game-rule 字段,直接持有自己的对象即可(从 `TargetHandle` downcast)。
    fn apply_impact(
        &self,
        target: &TargetHandle,
        impact: &ImpactEvent,
    ) -> Result<ImpactResult, String>;
}

/// 一次结算的产出。
#[derive(Default)]
pub struct ImpactBatchResult {
    /// 每个动作对应一条事实(成功与失败都有)。
    pub facts: Vec<Rc<ActionResolvedFact>>,
    /// 调用方 resolver 的原始结果,按动作顺序(跳过 None 事件)。
    pub results: Vec<ImpactResult>,
    /// 动作总数。
    pub action_count: i32,
    /// 成功数。
    pub succeeded_count: i32,
    /// 失败数(目标无效 / 事件为 None / 动作本身非法)。
    pub failed_count: i32,
}

/// Impact 阶段管线(ADR-0012 阶段④)。
///
/// 流程:`ResolvedAction[]` → `ActionTranslator` → `ImpactEvent` →
/// `ImpactResolver` → `ImpactResult` → `SimWorld` 事实流。
///
/// **引擎在这一步做的全部事**:排序、调接缝、把结果写成事实。
/// **引擎不做的事**:不知道数值、不知道胜负、不知道派系名。
pub struct ImpactPipeline {
    world: SharedSimWorld,
    translator: Rc<dyn ActionTranslator>,
    resolver: Rc<dyn ImpactResolver>,
    targets: Rc<dyn TargetLookup>,
}

impl ImpactPipeline {
    pub fn new(
        world: SharedSimWorld,
        translator: Rc<dyn ActionTranslator>,
        resolver: Rc<dyn ImpactResolver>,
        targets: Rc<dyn TargetLookup>,
    ) -> Self {
        ImpactPipeline {
            world,
            translator,
            resolver,
            targets,
        }
    }

    /// 结算一批动作。**不推进 tick**(那是 Decay 阶段的事)。
    pub fn resolve_batch(&self, actions: &[ResolvedAction]) -> Result<ImpactBatchResult, SimError> {
        let mut facts = Vec::new();
        let mut results = Vec::new();
        let mut batch = ImpactBatchResult::default();

        if actions.is_empty() {
            return Ok(batch);
        }

        // 稳定排序副本 —— 不改调用方的集合(硬约束 6)
        let mut sorted = actions.to_vec();
        sorted.sort_by(compare_actions);

        let view = self.world.borrow_mut().view();

        for action in &sorted {
            batch.action_count += 1;
            let fact_id = self.world.borrow_mut().next_fact_id();
            let cause = CauseRef::from_action(action.action_id);

            // --- 1. 翻译 ---
            let impact = match self.translator.translate(action, &view) {
                Err(msg) => {
                    // 调用方翻译器报错 → 该动作失败,但不中断整批
                    self.append_failure(
                        &mut facts,
                        fact_id,
                        action,
                        cause,
                        &format!("translate: {msg}"),
                    )?;
                    batch.failed_count += 1;
                    continue;
                }
                Ok(None) => {
                    // 不需结算 ≠ 失败:标为"已受理但无冲击"
                    self.append_skipped(&mut facts, fact_id, action, cause)?;
                    batch.succeeded_count += 1;
                    continue;
                }
                Ok(Some(ev)) => ev,
            };

            // --- 2. 解析目标 ---
            let target = self.resolve_target(&impact.target_id);
            let Some(target) = target else {
                self.append_failure(
                    &mut facts,
                    fact_id,
                    action,
                    cause,
                    &format!("unknown target '{}'", impact.target_id),
                )?;
                batch.failed_count += 1;
                continue;
            };

            // --- 3. 裁决(调用方判定) ---
            let result = match self.resolver.apply_impact(&target, &impact) {
                Err(msg) => {
                    self.append_failure(
                        &mut facts,
                        fact_id,
                        action,
                        cause,
                        &format!("resolve: {msg}"),
                    )?;
                    batch.failed_count += 1;
                    continue;
                }
                Ok(result) => result,
            };

            // --- 4. 成功:写结果事实 ---
            batch.succeeded_count += 1;
            let verdict = result.verdict.clone();
            results.push(result);

            let at = self.world.borrow().current_tick();
            let fact = Rc::new(ActionResolvedFact::new(
                fact_id,
                at,
                cause,
                action.action_id,
                action.agent_id,
                action.schema.clone(),
                true,
                verdict,
            ));
            self.world.borrow_mut().append(fact.clone())?;
            facts.push(fact);

            // 结算产生的状态变化 → StateChangedFact(因果指向本动作)
            let result = results.last().expect("刚 push");
            self.append_state_changes(result, fact_id)?;
        }

        batch.facts = facts;
        batch.results = results;
        Ok(batch)
    }

    fn resolve_target(&self, target_id: &str) -> Option<TargetHandle> {
        if target_id.is_empty() {
            return None;
        }
        // 按 AgentId 解析(ImpactPipeline 的快路径)
        match target_id.parse::<i32>() {
            Ok(agent_id) => self.targets.get(agent_id),
            Err(_) => None,
        }
    }

    fn append_failure(
        &self,
        facts: &mut Vec<Rc<ActionResolvedFact>>,
        fact_id: crate::world::fact::FactId,
        action: &ResolvedAction,
        cause: CauseRef,
        reason: &str,
    ) -> Result<(), SimError> {
        let at = self.world.borrow().current_tick();
        let fact = Rc::new(ActionResolvedFact::new(
            fact_id,
            at,
            cause,
            action.action_id,
            action.agent_id,
            action.schema.clone(),
            false,
            Some(reason.to_string()),
        ));
        self.world.borrow_mut().append(fact.clone())?;
        facts.push(fact);
        Ok(())
    }

    fn append_skipped(
        &self,
        facts: &mut Vec<Rc<ActionResolvedFact>>,
        fact_id: crate::world::fact::FactId,
        action: &ResolvedAction,
        cause: CauseRef,
    ) -> Result<(), SimError> {
        let at = self.world.borrow().current_tick();
        let fact = Rc::new(ActionResolvedFact::new(
            fact_id,
            at,
            cause,
            action.action_id,
            action.agent_id,
            action.schema.clone(),
            true,
            Some("no-impact".to_string()),
        ));
        self.world.borrow_mut().append(fact.clone())?;
        facts.push(fact);
        Ok(())
    }

    fn append_state_changes(
        &self,
        result: &ImpactResult,
        action_fact_id: crate::world::fact::FactId,
    ) -> Result<(), SimError> {
        let cause = CauseRef::from_fact(action_fact_id);
        let at = self.world.borrow().current_tick();

        // 净结果变化 → StateChangedFact(Set 语义:结算后的绝对值)
        // 字段名由调用方给定,引擎只按键写事实,不解释、不产生任何预设词汇。
        for c in &result.changes {
            if !c.changed() {
                continue;
            }
            self.append_state(
                at,
                cause,
                field_path(result.target_id.as_deref(), &c.field),
                c.after,
            )?;
        }
        Ok(())
    }

    /// 写一条 f32 状态变更事实。
    ///
    /// 注意:`PayloadRef.content_id` 是 i64,不承载浮点值。这里用
    /// `to_bits` 把 f32 的位模式放进 `content_id` —— 位模式无损,
    /// 调用方可逆回原值。引擎**不解释**这个数值(硬约束:引擎不解析载荷),
    /// 它只是一个稳定的、内容寻址的槽位。
    fn append_state(
        &self,
        at: i32,
        cause: CauseRef,
        path: String,
        value: f32,
    ) -> Result<(), SimError> {
        let bits = value.to_bits() as i64;
        let id = self.world.borrow_mut().next_fact_id();
        self.world.borrow_mut().append(Rc::new(StateChangedFact {
            id,
            at,
            cause,
            subject_path: path,
            op: crate::world::fact::MutationOp::Set,
            value: crate::events::envelope::PayloadRef {
                schema: "f32.v1".to_string(),
                content_id: bits,
                size_bytes: 4,
            },
        }))?;
        Ok(())
    }
}

fn field_path(target_id: Option<&str>, field: &str) -> String {
    format!("entities.{}.{}", target_id.unwrap_or(""), field)
}

/// 稳定排序:seq asc → agentId asc → schema ordinal。
#[must_use]
pub fn compare_actions(a: &ResolvedAction, b: &ResolvedAction) -> std::cmp::Ordering {
    a.seq
        .cmp(&b.seq)
        .then_with(|| a.agent_id.cmp(&b.agent_id))
        .then_with(|| ordinal_cmp(&a.schema, &b.schema))
}

/// C# `FindFact` 的对应物:在事实流尾部反向查 ActionResolvedFact。
/// (Rust 侧 resolve_batch 直接持有 Rc,不需要反查;本函数供调用方复现
/// C# 诊断路径。)
#[must_use]
pub fn find_fact(
    world: &SharedSimWorld,
    id: crate::world::fact::FactId,
) -> Option<Rc<ActionResolvedFact>> {
    let w = world.borrow();
    for f in w.history().iter().rev() {
        if f.id() == id {
            return f.as_any().downcast_ref::<ActionResolvedFact>().map(|_| {
                Rc::new(clone_action_fact(
                    f.as_any()
                        .downcast_ref::<ActionResolvedFact>()
                        .expect("已判型"),
                ))
            });
        }
    }
    None
}

fn clone_action_fact(f: &ActionResolvedFact) -> ActionResolvedFact {
    f.clone()
}

/// 事实句柄 → Rc 包装的辅助(WorldFact 无 Clone for dyn)。
/// 供 find_fact 使用;与 history 里的 Rc 共享需向上转型,这里退而取值拷贝。
pub type HistoryFact = FactHandle;

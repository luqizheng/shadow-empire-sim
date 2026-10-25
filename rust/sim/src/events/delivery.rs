//! `MessageDelivery.cs` 移植 —— 投递层数据形状。
//!
//! 本文件只定义"消息长什么样 + 投递参数表长什么样",不含调度。
//! 调度(入队 / 到期投递 / 在途投影)在 `MessageBus`。
//!
//! 承重墙(agents/constraints.md §四.5 #8):任何"某主体知道了某件事"
//! 都必须由一条 Message 承载,不得绕过总线直接读全局状态。
//! 本文件是那条"唯一路径"的载体。

use std::collections::HashMap;

use crate::error::SimError;
use crate::events::pending::OccurredEvent;

/// 投递渠道(ADR-0006 D3 · 1911-1937 技术条件下的默认表)。
///
/// 数值(延迟区间 / 保真度基准)**不进代码**,进 `data/tuning/*.json`(公理 1)。
/// 本枚举只是渠道的**身份**,不是它的参数。
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum DeliveryChannel {
    /// 亲见 / 同城。
    Direct,
    /// 电报(有电报局的城市)。
    Telegraph,
    /// 报纸(通商口岸 / 省会)。
    Newspaper,
    /// 私人信函 / 信使(跨省)。
    Courier,
    /// 口耳相传(边远 / 乡村)。
    WordOfMouth,
}

impl DeliveryChannel {
    /// 枚举名 → 值(JSON `ParseEnum` 用)。
    #[must_use]
    pub fn from_name(s: &str) -> Option<Self> {
        match s {
            "Direct" => Some(DeliveryChannel::Direct),
            "Telegraph" => Some(DeliveryChannel::Telegraph),
            "Newspaper" => Some(DeliveryChannel::Newspaper),
            "Courier" => Some(DeliveryChannel::Courier),
            "WordOfMouth" => Some(DeliveryChannel::WordOfMouth),
            _ => None,
        }
    }
}

/// 听众档(ADR-0006 D4 · 与事件机密程度**共用同一 0-4 标尺**)。
///
/// 入队判定:`listener_tier >= event.secrecy`;
/// 例外:发起者与共谋者无条件入队(自涉豁免)。
/// 这不是"重要性排序",是"渗透度排序"——同一把尺子的另一端。
#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash)]
pub enum ListenerTier {
    /// 0 · 平民聚合层。
    Populace = 0,
    /// 1 · 普通成员。
    OrdinaryMember = 1,
    /// 2 · VIP 人物。
    Vip = 2,
    /// 3 · 势力核心 / 家族主事 / 党派领袖。
    FactionCore = 3,
    /// 4 · 间谍网 / 守夜司。
    Spymaster = 4,
}

/// 消息 = 一次事件抵达**某一个** listener 的副本(ADR-0006 D1)。
///
/// 同一事件对 N 个可见 listener 产生 N 条 Message,各自有独立的
/// `t_arrive` 与 `fidelity`。本类型同时是 ADR-0006 D7 的 MessageNode ——
/// 入队即进 `WorldHistory`(在途消息是世界史的**投影**,不是独立队列)。
///
/// 与 C# 的差异:`ListenerId` 非空由类型保证(C# `RecordMessage` 拒绝 null;
/// 其余路径对 null 的容忍在 Rust 里不可达)。
#[derive(Debug, Clone)]
pub struct Message {
    /// 源事件 id(对应 `OccurredEvent.id`)。
    pub event_id: i32,
    /// 接收者 id(与 `Target::id` 同一命名空间)。
    pub listener_id: String,
    /// 抵达 tick(绝对值)= tOccur + delay(渠道, 机密, 抖动)。
    pub t_arrive: i32,
    /// 到达保真度 0-1(= fidelityBase[渠道] × tierFidelityMul[听众档])。
    pub fidelity: f64,
    /// 抵达渠道。
    pub channel: DeliveryChannel,
    /// 事件发生 tick(绝对值)。
    ///
    /// 修订留痕(C# 原文):ADR-0006 D1 枚举 Message 字段时不含 tOccur,
    /// 但 D7 把在途消息定义为 `投影查询(tOccur ≤ now < tArrive)` ——
    /// 缺了 tOccur,D7 的"纯投影"名不副实。故本字段是 D7 的必要补全。
    pub t_occur: i32,
}

impl Message {
    /// 该消息在 `tick` 是否仍"在路上"(ADR-0006 D7)。
    #[must_use]
    pub fn is_in_flight_at(&self, tick: i32) -> bool {
        self.t_occur <= tick && tick < self.t_arrive
    }

    /// 投递台账的去重键(eventId + listenerId 唯一)。
    #[must_use]
    pub fn key(&self) -> String {
        format!("{}:{}", self.event_id, self.listener_id)
    }
}

/// 单个渠道的投递参数(ADR-0006 D3)。
/// 延迟与保真度**一律查表**,禁止解析式(ADR-0001 D4 禁超越函数)。
#[derive(Debug, Clone)]
pub struct DeliveryChannelRule {
    pub channel: DeliveryChannel,
    /// 基础延迟下限(tick 计数;调用方按自身 tick 密度换算物理时长)。
    pub delay_min_ticks: i32,
    /// 基础延迟上限(tick 计数,含)。
    pub delay_max_ticks: i32,
    /// 保真度基准 0-1。
    pub fidelity_base: f64,
}

impl DeliveryChannelRule {
    pub fn new(
        channel: DeliveryChannel,
        delay_min_ticks: i32,
        delay_max_ticks: i32,
        fidelity_base: f64,
    ) -> Self {
        DeliveryChannelRule {
            channel,
            delay_min_ticks,
            delay_max_ticks,
            fidelity_base,
        }
    }
}

/// 投递参数表(ADR-0006 D3 + D8 · 数值来自 `data/tuning/*.json`,公理 1)。
///
/// 时间口径(ADR-0001):delay 一律为 **tick 计数**,引擎不感知 tick 的
/// 物理时长,调用方须按自身 tick 密度自行换算。
#[derive(Debug, Default)]
pub struct DeliveryTable {
    rules: HashMap<DeliveryChannel, DeliveryChannelRule>,
    /// 机密程度对延迟的**乘子**(键 = secrecy 0-4;缺键 = 1.0 不减速)。
    pub secrecy_delay_mul: HashMap<i32, f64>,
    /// 听众档对保真度的**乘子**(键 = tier 0-4;缺键 = 1.0 不衰减)。
    pub tier_fidelity_mul: HashMap<i32, f64>,
}

impl DeliveryTable {
    pub fn new() -> Self {
        Self::default()
    }

    /// 登记渠道参数。
    ///
    /// # Errors
    /// 延迟下限为负 / 上限小于下限 / 保真度基准越界(硬约束 5)。
    /// 同渠道重复登记按 C# 语义**覆盖**(indexer 赋值)。
    pub fn add(&mut self, rule: DeliveryChannelRule) -> Result<(), SimError> {
        if rule.delay_min_ticks < 0 {
            return Err(SimError::InvalidArgument(format!(
                "投递延迟下限不得为负 ({}); 参数: delay_min_ticks",
                rule.delay_min_ticks
            )));
        }
        if rule.delay_max_ticks < rule.delay_min_ticks {
            return Err(SimError::InvalidArgument(format!(
                "投递延迟上限不得小于下限 ({} < {}); 参数: delay_max_ticks",
                rule.delay_max_ticks, rule.delay_min_ticks
            )));
        }
        if !(0.0..=1.0).contains(&rule.fidelity_base) {
            return Err(SimError::InvalidArgument(format!(
                "保真度基准必须落在 0-1 ({}); 参数: fidelity_base",
                rule.fidelity_base
            )));
        }
        self.rules.insert(rule.channel, rule);
        Ok(())
    }

    #[must_use]
    pub fn has(&self, channel: DeliveryChannel) -> bool {
        self.rules.contains_key(&channel)
    }

    /// 取渠道参数。缺表 = 配置错误,**必须报错不得静默兜底**。
    ///
    /// # Errors
    /// 渠道未登记(`SimError::Configuration`)。
    pub fn get(&self, channel: DeliveryChannel) -> Result<&DeliveryChannelRule, SimError> {
        self.rules.get(&channel).ok_or_else(|| {
            SimError::Configuration(format!(
                "投递参数表缺渠道 {channel:?} —— 请检查 data/tuning 的 delivery 段（ADR-0006 D3）"
            ))
        })
    }

    /// 全部渠道参数(顺序不保证 —— 调用方不得依赖;与 C# Dictionary 枚举同).
    #[must_use]
    pub fn all_rules(&self) -> Vec<&DeliveryChannelRule> {
        self.rules.values().collect()
    }

    /// 机密程度对延迟的乘子。缺键 = 1.0(不减速)。
    #[must_use]
    pub fn secrecy_delay_multiplier(&self, secrecy: i32) -> f64 {
        self.secrecy_delay_mul.get(&secrecy).copied().unwrap_or(1.0)
    }

    /// 听众档对保真度的乘子。缺键 = 1.0(不衰减)。
    #[must_use]
    pub fn tier_fidelity_multiplier(&self, tier: ListenerTier) -> f64 {
        self.tier_fidelity_mul
            .get(&(tier as i32))
            .copied()
            .unwrap_or(1.0)
    }
}

/// 渠道路由策略(ADR-0006 D3:**渠道由地理与技术条件决定**)。
///
/// 为什么是 trait 而不是引擎内置实现:渠道选择需要"城市间位置关系 /
/// 电报局分布 / 通商口岸"这类**游戏层**数据,而引擎不认识具体地名。
/// 故引擎只定义契约,由调用方注入。
///
/// 返回 `None` = 该渠道对这条 listener 不可达(本消息不投递)。
/// 注意这与 D4 的机密判定不同:D4 由 `MessageBus` 按 `tier >= secrecy` 判定,
/// 本 trait 只管"走哪条路"。
pub trait MessageRouting {
    /// `listener_id` 是 `Target::id` 的快照(机制中立字符串)—— 路由策略
    /// 基于字符串命名空间,因投递表 / 地理 / 技术条件仍是字符串关联。
    fn channel_for(
        &self,
        ev: &OccurredEvent,
        listener_id: Option<&str>,
        tier: ListenerTier,
    ) -> Option<DeliveryChannel>;
}

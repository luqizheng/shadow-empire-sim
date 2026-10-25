//! ShadowEmpire.Sim 引擎内核的 Rust 移植。
//!
//! 对应 C# 工程 `ShadowEmpire.Sim`(net8.0 类库)。移植规约、与 C# 的显式差异表、
//! golden 逐位对拍机制见仓库 `rust/PORTING.md`。
//!
//! 硬约束与 C# 侧一致(见仓库根 CLAUDE.md):
//! * 零第三方依赖(含 dev-dependencies);
//! * 唯一随机源:随机只走 [`rng::SimRng`];
//! * 可复现排序:跨主体迭代显式稳定排序,不依赖 HashMap 枚举序;
//! * 不静默降级:缺配置 / 越界参数返回 `Err`,不猜默认值。
//!
//! 分层(C# 文件夹 → Rust 模块):`core` / `world` / `events` / `decision`,
//! 全部类型在 crate 根重导出(对应 C# 的平铺命名空间)。

#![forbid(unsafe_code)]

pub mod compat;
pub mod core;
pub mod decision;
pub mod error;
pub mod events;
pub mod field_key;
pub mod rng;
pub mod warmer;
pub mod world;

pub use error::{Shared, SimError};
pub use field_key::{field_catalog, ErasedFieldKey, FieldBinding, FieldKey};
pub use rng::SimRng;
pub use warmer::{AgentId, SimRngWarmer};

// ---- C# 平铺命名空间的对应面:核心类型在 crate 根重导出 ----

// Core 层
pub use core::binder::{DelegateFieldBinder, FieldBinder, FieldBinderValidator};
pub use core::condition_combinators::CompositeCondition;
pub use core::condition_evaluator::{ConditionEvaluator, ConditionResult, ConditionTrace};
pub use core::conditions::{Condition, ConditionHandle, ConditionStatus, ConditionVerdict};
pub use core::enums::{EventSource, PriorityLevel};
pub use core::game_data::{ExplicitGameDataPaths, GameDataPaths, JsonLoader, SeedLoader};
pub use core::impact_pipeline::{ActionTranslator, ImpactPipeline, ImpactResolver, TargetLookup};
pub use core::impact_types::{FieldChange, ImpactEvent, ImpactResult};
pub use core::json::{self, JsonValue};
pub use core::path_condition::{ConditionOp, PathCondition, PathResolver};
pub use core::sim_loop::{SimLoop, SimLoopState, SimPhase, StrategicCadence, StrategicScheduler};
pub use core::target::{Target, TargetHandle};

// World 层
pub use world::fact::{
    ActionResolvedFact, AgentSelfStateChangedFact, CausalChain, CauseKind, CauseRef, FactHandle,
    FactId, MessageCancelledFact, MessageIssuedFact, MutationOp, RelationChangedFact,
    StateChangedFact, WorldFact,
};
pub use world::relation_key::RelationKey;
pub use world::sim_world::{Relation, SharedSimWorld, SimWorld, WorldView};
pub use world::world_context::WorldContext;
pub use world::world_history::{CausalNode, WorldHistory};
pub use world::world_state::{entity_field, WorldState};
pub use world::world_state_reader::{EntityRegistryFace, InMemoryEntityRegistry, WorldStateReader};

// Events 层
pub use events::bus::{ListenerRegistration, MessageBus};
pub use events::delivery::{
    DeliveryChannel, DeliveryChannelRule, DeliveryTable, ListenerTier, Message, MessageRouting,
};
pub use events::engine::{
    DefaultEventClassifier, DefaultEventFormatter, DefaultInitiatorClassifier, EventClassifier,
    EventEngine, EventFormatter, InitiatorClassifier,
};
pub use events::envelope::{MessageEnvelope, MessageId, PayloadRef, TrustLevel};
pub use events::pending::{OccurredEvent, PendingOccurrence};
pub use events::perception::{PerceptionView, PerceptionViewCache, TickScopedViewCache};
pub use events::perception_loop::{PerceptionDecisionLoop, PerceptionDecisionResult};
pub use events::router::EventRouter;
pub use events::routing::{InFlightQueue, RoutePlanner, RoutedRecipient};
pub use events::skeleton::{
    ConditionEvidence, ConditionMode, ConditionSet, EventSkeleton, GeoRef, Resolution,
    ResolutionOutcome, ResolutionStatus,
};

// Decision 层
pub use decision::action_submitter::{ActionSubmitter, ActionSubmitterFace, ResolvedAction};
pub use decision::agent::{
    Agent, BehaviorCatalog, DefaultSimLoopConfig, PerceptionBody, PerceptionEvent, SimLoopConfig,
};
pub use decision::ai_driver::{AiDriver, LlmCallOptions, LlmReply};
pub use decision::behavior_nodes::{
    BehaviorNode, BuiltinAiDriver, IdleNode, ReactiveDefendNode, RelationDrivenNode,
    ThreatResponseNode,
};
pub use decision::caches::{
    DecisionCache, DecisionCacheKey, DecisionCacheKeys, DisposableTargetProfileCache,
    InMemoryDecisionCache, NullDecisionCache, TargetProfile, TargetProfileProvider,
};
pub use decision::registry::AgentRegistry;

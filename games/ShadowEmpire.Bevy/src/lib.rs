//! ShadowEmpire 的 Bevy 前端最小装配样板。
//!
//! 本 crate 是 `shadow-empire-sim` 引擎内核的**消费者**(Bevy 前端),
//! 演示三件事:
//!
//!   1. **引擎状态怎么放进 Bevy** —— 引擎是单线程确定性的(`Rc<RefCell<T>>`),
//!      而 Bevy 的普通 Resource 要求 `Send + Sync` → 用 `NonSendMut<T>` 独占资源。
//!   2. **判定权在游戏侧** —— 引擎只提供管道与契约;动作翻译、结算规则、
//!      收件人裁决、战略节奏全部由本 crate 实现(`seams.rs`)。
//!   3. **看见 ≠ 知道** —— 目击报告必须走引擎的消息路径(有延迟、可信度差异),
//!      AI 决策只读自己的私有信念。
//!
//! 玩法:两军对垒。单位看见射程内的敌人 → 发报告(走消息)→ 同侧同伴延迟
//! 1~3 刻得知 → 按信念开火或推进 → 结算扣血 → 阵亡即分胜负。

pub mod climate;
pub mod game;
pub mod intent;
pub mod plugin;
pub mod seams;

pub use climate::{Climate, Season, WeatherKind};
pub use game::{GameMap, GameState, Side, Unit, UnitKind};
pub use intent::Outcome;
pub use plugin::{
    build_app, build_sim, build_sim_seeded, step_sim, ShadowEmpireSimPlugin, SimSnapshot, SimState,
    UnitView,
};
pub use seams::SEED;

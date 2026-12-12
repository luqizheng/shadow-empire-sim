# Rust 移植规约(rust/)

`ShadowEmpire.Sim` 引擎内核 → Rust crate 的移植规约、C#↔Rust 映射表、
显式差异清单与逐位对拍机制。

**目标**:Bevy 前端直接以 crate 形式消费同一套确定性模拟内核;
C# 侧(现居 `verify/`,**2026-12-12 起恢复维护**,2026-12-10 曾短暂归档)
用于数据推演与数据测试;当前引擎语义与验收以 Rust 为准(见下方方向更新)。

> ## 方向更新(2026-10-27 起):Rust 为主实现,.NET 侧转数据推演与数据测试
> ## 再更新(2026-12-12 起):C# 镜像恢复维护(2026-12-10 的归档解除)
>
> 移植已完成的今天,主从关系翻转:**引擎以 `rust/sim` 为主实现,新引擎特性在此首发,
> 引擎语义以 Rust 源码为基准**;C# 侧(现居 `verify/`)不再承担引擎语义基准,
> 角色转为**数据推演与数据测试**(种子推演 / 世界线输出 / 机制测试 / 跨语言对拍)。
> 本文件的映射表与差异表继续双向适用 —— 只是"移植一个新模块"的
> 六步流程反向走:先写 Rust,再镜像 C#,golden 向量仍由 C# 侧
> `verify/ParityDump` 采样生成(算法变更后重生成并提交)。
> (2026-12-10 曾收紧为"C# 镜像 archived / unmaintained",2026-12-12 解除;
>  PERF-ROUTING-03 路由索引调优为恢复后第一次两侧同步。)
> **游戏层不再双维护**:`games/ShadowEmpire.Bevy` 独走,
> `verify/ShadowEmpire.WarCore` 冻结,仅作气候跨语言 golden 的生成器。

## 路线与进度

移植顺序 = C# 分层自底向上(见根 CLAUDE.md「分层与依赖方向」)。
**引擎全部 46 个源文件已移植完毕(2026-10-25)**;`WorldTick.cs` 已废弃未移植(C# 侧同样 `[Obsolete]`)。

| 阶段 | C# 源 | Rust 模块 | 状态 |
|---|---|---|---|
| 样板 | `Core/SimRNG.cs` | `rng` | ✅(逐位对拍) |
| 样板 | `Core/SimRngWarmer.cs` | `warmer` | ✅ |
| 样板 | `Core/FieldKey.cs` | `field_key` | ✅ |
| A 基础 | `Enums` · `ImpactTypes` · `WorldHistory` · `RelationKey` | `core::{enums,impact_types}` · `world::{world_history,relation_key}` | ✅ |
| B 世界状态 | `WorldState` · `SimWorld` · `WorldFact` · `WorldStateReader` + `IFieldBinder` 全家 | `world::{world_state,sim_world,fact,world_state_reader}` · `core::binder` | ✅ |
| C 条件系统 | `Conditions` · `ConditionEvaluator` · `ConditionCombinators` · `PathCondition` | `core::{conditions,condition_evaluator,condition_combinators,path_condition}` | ✅ |
| D 事件管道 | `EventSkeleton` · `PendingOccurrence` · `EventEngine` · `ImpactPipeline` · `IActionSubmitter` | `events::{skeleton,pending,engine}` · `core::{impact_pipeline}` · `decision::action_submitter` | ✅ |
| E 投递感知 | `MessageBus` · `MessageDelivery` · `MessageEnvelope` · `MessageRouting(InFlightQueue)` · `EventRouter` · `PerceptionViewCache` · `PerceptionDecisionLoop` | `events::{bus,delivery,envelope,routing,router,perception,perception_loop}` | ✅ |
| I 接缝 | 全部 `I*` 接缝接口 + `IAgentRegistry` · `TargetAdapter` | 各层 trait + `core::target` + `decision::registry` | ✅ |
| Decision | `IAgent` · `LlmCapableAgent` · `BehaviorNodes` · `DecisionCaches` · `IAiDriver` | `decision::{agent,behavior_nodes,caches,ai_driver}` | ✅ |
| 编排 | `SimLoop`(六阶段 + 朝会状态机 + 战略接缝) | `core::sim_loop` | ✅ |
| J 装配 | `IGameDataPaths` · `JsonLoader` · `SeedLoader` | `core::{game_data,json}` | ✅ |

**移植期验收(历史口径,移植已完成,不再适用)**:每个模块 = ①既有 C# 测试逐条移植
(标注出处)②需要跨语言逐位一致的(随机、哈希、浮点路径)补 golden 向量
③`cargo test` 全绿 ④clippy `-D warnings` 干净。

**当前状态(2026-12-10 起,Rust-only)**:验收只看 Rust 侧 —— `cargo test` 全绿 +
clippy 干净。当前 99 个测试:76 单元 + 6 集成(`engine_loops`)+ 16 路由
(`routing_index`,PR #5)+ 1 doctest,2026-12-10 实测全绿。
`WorldView::compute_hash` / `MessageId` / `FactId` / `DecisionCacheKeys` 的哈希算法
与 C# 逐位一致(前者由单元测试锁语义,golden 对拍覆盖 RNG 与 warmer 键)为移植期成果。
**C# 侧 158 个测试是归档前历史数据,2026-12-10 起不再运行、不作为任何验收依据** ——
不存在"Rust/C# 双绿"的当前口径。

**未移植(有意)**:LLM 战略驱动(`LlmDecisionDriverBase` / LLamaSharp)——
Rust 侧由调用方实现 `StrategicScheduler` / `AiDriver` trait
(llama-cpp-2 / Ollama HTTP 等),引擎侧零 vendor 依赖的纪律不变。

## 构建 / 测试 / 对拍

```bash
cargo test --manifest-path rust/Cargo.toml               # Rust 侧验收:单元测试 + doctest + 黄金向量复算
cargo clippy --manifest-path rust/Cargo.toml --all-targets -- -D warnings
cargo fmt --manifest-path rust/Cargo.toml                # 提交前
```

黄金向量 `rust/sim/tests/golden/rng_vectors.txt` **提交进 git**,历史上由 C# 侧
(`verify/ParityDump`,数据测试工具,不进 sln,经反射读 private 成员)采样生成,
Rust 只复算断言。文件缺失时对拍测试直接失败(不静默跳过,硬约束 5)。
**2026-12-12 起 C# 镜像恢复维护(2026-12-10 的归档解除):黄金向量对拍约束恢复** ——
引擎算法改动两侧同步改;`dotnet run --project verify/ParityDump` 重生成向量并提交
(仓库根目录执行;语义中立改动重生成后应零变化 —— 向量变了而两侧测试不同绿 = 对拍断裂)。

## 映射规约(全模块遵守)

| C# | Rust | 备注 |
|---|---|---|
| namespace / 文件夹 | `mod` 树,`lib.rs` 平铺声明并 `pub use` 到根 | 文件名 snake_case |
| `interface IXxx` | `trait Xxx` | **按消费面切最小契约**:`PrimeAll` 只消费 `a.Id` → `warmer::AgentId` |
| 接缝注入(硬约束 4 / S-1) | 泛型参数(静态分发) | 需要异构集合时才 `dyn Trait` |
| `SimConfigurationException` | `SimError::Configuration` | |
| `ArgumentException` | `SimError::InvalidArgument` | |
| `ArgumentNullException` | **不可表示** | 引用非空由类型系统保证,整个异常类消失 |
| 算术陷阱(除零等) | panic | 与 C# 运行时崩溃等价,不走 `Result` |
| `null` 字符串 | `Option<&str>` | `None` ≡ C# null;哈希层面 `Some("")` 等价(零字节) |
| `null` 实体 | `Option<&T>` | |
| `out` 参数(`TryGet(x, out v)`) | 返回 `Option<T>` | 不造默认值 |
| `unchecked` 溢出运算 | 显式 `wrapping_*`;回绕强转写 `as u32` | debug/release 与 C# 一致,不依赖 overflow-checks 开关 |
| `Dictionary<K,V>`(消费其枚举序) | `BTreeMap` 或调用方排好序的切片 | 硬约束 6:C# Dictionary 枚举序是实现细节 |
| class 身份令牌(`ReferenceEquals`) | `PartialEq` 按不可变名判等 | 见 `field_key`(差异表 #3) |
| xunit `[Fact]` | `#[test]` / doctest | 每条测试注释标明 C# 出处 |

库代码纪律:`#![forbid(unsafe_code)]`;禁止 `unwrap()/expect()`(测试与 doctest 除外);
禁止 panic(除算术陷阱);**零第三方依赖,dev-dependencies 同样为零**
(对拍用行式文本,不引 serde —— 对应硬约束 1)。

## 显式差异表(每一条都是裁定,不是疏忽)

1. **`SimRNG::weighted_random`**:C# 收 `Dictionary<T,float>` 按枚举序累加 ——
   依赖实现细节枚举序,与硬约束 6 冲突(引擎内当前**零调用**,属潜伏债务)。
   Rust 改收**调用方排好序的切片**,空输入返回 `None`(C# 返回 `default(T)`,
   硬约束 5 意义上的静默降级,借移植消除)。golden 的 p 段在 C# 侧依赖
   「无删除时 Dictionary 按插入序枚举」这一 .NET 8 实际成立的实现细节。
2. **`NextInt` 保真 wart**:模偏置、`(max-min)` 回绕、结果回绕**按原样移植**
   (port bugs as bugs)。单独修任何一侧都会与 C# 回放序列断裂;
   要修必须 C#/Rust 同步改并重新生成 golden。`weighted_random` 的
   全零权重回落末项同理。
3. **`FieldKey` 身份**:C# 靠单例 `ReferenceEquals`;Rust 按 `name` 判等
   (键名唯一是调用方契约,由将来的 binder 装配期校验兜底)。
4. **`SimRngWarmer` 缓存派生态**:C# `Prime` 构造 `SimRNG` 后即丢弃
   (纯计算,Rust 优化器可整个消除);Rust 把派生出的 4-uint 状态存入内部
   map —— 既是真实 warm,行为(幂等 / `WarmedCount` / 不消耗熵)与 C# 完全一致。
   消费接口(`SimRng::from_state`)随 Decision 层移植提供。
5. **`NextFloat` 两段舍入**:C# 先 f32 算 `max-min` 再提升 f64 插值、最后转回
   f32 —— Rust 逐段对齐,任何一段省略都会位型漂移(golden r 段锁死)。
6. **反射退路折叠**:C# `WorldStateReader.TryReadEntityField`(运行时反射找
   public 属性/字段)在 Rust 无对应物 —— 同名读取折叠为
   `WorldState::try_read_field`(调用方按名自查,默认 `None`)。注入
   `FieldBinder` 后仍是快路径 + 退路的次序;「拼错字段名静默 Unknown」的
   C# 语义与 `FieldBinderValidator` 装配期拦截都原样保留。
7. **命名冲突让位**:C# 靠命名空间区分的同名类型,Rust 平铺命名空间后改名:
   条件查询契约保留 `WorldContext`(与 C# 同名),事实流是 `SimWorld`;
   注册表契约是 `EntityRegistryFace`,内存实现是 `InMemoryEntityRegistry`;
   动作提交契约是 `ActionSubmitterFace`,默认实现是 `ActionSubmitter`。
   `TargetAdapter` 的 object→ITarget 适配在 Rust 不需要(trait 即适配)。
8. **三态条件面折叠**:C# `IConditionDetail` 可选接口 → `Condition` trait 的
   `evaluate_detail` 默认方法(默认 `None` = 只实现 bool 面)。语义与 C#
   「未实现 detail 的条件 Resolved 恒真」一致。
9. **可选接口 → 默认方法**:`ITickAwareAgent.OnTick` / `ILlmCapableAgent` 的
   "可选实现 + `as` 转型探测"折叠为 `Agent` trait 的无操作默认方法
   (`on_tick` / `llm_capable` / `is_player`)。非实现者调它本就无事发生,
   探测语义等价。
10. **战略层去 async**:C# `StrategicScheduler.RunAsync` 返回 Task 与玩家决策
    并行;Rust 零依赖约束下接缝为**同步**(`run`)。真并行由调用方在自己
    线程跑调度器后 `SimLoop::submit_strategic_result` 交回。可复现语义不受
    影响(动作提交仍按 agentId 稳定排序);战术层本就零 LLM,不受波及。
    `InFlightQueue::decide` 的"未注入真 planner"装配错误在 trait 面以 panic
    表达(C# 抛异常同语义:响亮失败)。
11. **接缝错误走类型**:C# 用 try/catch 包住 `IActionTranslator.Translate` /
    `IImpactResolver.ApplyImpact` 的实现方异常(坏动作失败但不中断整批);
    Rust 接缝签名直接带 `Result<_, String>`,`Err` 即失败 —— 语义等价,
    不需要真 panic。`WorldHistory` 的因果节点 stateChanges 用 `BTreeMap`
    (C# Dictionary 插入序):仅影响人读文本的键顺序,不影响机制。
12. **同一对象多处持有 → 共享句柄**(2026-10-26,Bevy 装配时暴露):
    C# 里 `Battle` 持有 `_eventRouter` / `_submitter`,并把**同一个对象**
    传给 `SimLoop`(引用语义)。Rust 所有权模型下必须显式共享:
    `SimLoop` 改持 `SharedEventRouter`(`Rc<RefCell<EventRouter>>`)与
    `SharedActionSubmitter`(`Rc<RefCell<ActionSubmitter>>`)。
    C# 的 `Rc` 缺失不影响语义 —— 共享句柄是同一件事的 Rust 表达。
13. **感知载荷收紧成枚举**(2026-10-26,Bevy 装配时暴露):C# 的
    `PerceptionEvent.Payload` 是 `object`(栈一约定为 `OccurredEvent`,
    栈二约定为 `MessageEnvelope`)。Rust 侧折成
    `PerceptionBody::{Occurred { event, copy }, Envelope}` —— 两种形状都
    显式,不会出现"塞了第三种东西"。这正是本仓库一贯的做法:让错误写法
    做不到。栈一的 `event` 允许 `None`(对齐 C# `Payload` 可为 null)。
14. **与 Bevy 的 `Send + Sync` 冲突**(2026-10-26,Bevy 装配时暴露):
    引擎内核是单线程确定性的(内部 `Rc<RefCell<T>>`),而 Bevy 的普通
    `Resource` 要求 `Send + Sync`,`Local<T>` 也要求 `T: Send` ——
    两条路都走不通。出路是 `NonSendMut<T>`(只要求 `T: 'static`),
    代价是访问它的系统独占且单线程执行 —— 恰好与引擎的确定性一致。
    见 `games/ShadowEmpire.Bevy/README.md` §①。

## 移植一个新模块的操作顺序

> 引擎移植已全部完成(2026-10-25)。新引擎特性**先在 `rust/sim` 开发**,验收以 Rust 侧
> `cargo test` 全绿 + clippy 干净为准,再镜像回 C# 侧(先 Rust 后 C#,2026-10-27 口径;
> 2026-12-10 曾随归档暂停,2026-12-12 起恢复两侧同步);下列步骤仅说明当年 C#→Rust 的移植方法。

1. 通读 C# 源文件与 `docs/engine/` 对应章节、ADR;
2. 建 `src/<mod>.rs`,按映射规约翻译;`unchecked` / 位运算逐行核对;
3. 移植既有测试(注释标 C# 出处),补结构性测试(确定性、排序、错误路径);
4. 判断是否需要 golden:凡跨语言逐位一致(随机、哈希、浮点路径)→
   扩展 `verify/ParityDump`(同时跑两遍自检,防采样本身不确定);
5. `cargo fmt && cargo clippy -- -D warnings && cargo test`;
6. 在本文件进度表打勾;若引入新映射规则或差异,先补上表再合码。

## 关于测试纪律的说明

golden 文件是**引擎机制自身的位型**(随机数序列、哈希键),不是游戏数据 ——
不含任何势力名 / 剧本数值,「删掉调用方整个数据目录,测试仍须全绿」的判据
在 Rust 侧依然成立。

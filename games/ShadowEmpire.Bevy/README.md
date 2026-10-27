# ShadowEmpire.Bevy —— Bevy 前端最小装配样板

**Bevy(Rust)消费 `shadow-empire-sim` 引擎内核的最小可运行样板。**

引擎内核在 [`rust/sim`](../../rust/sim)(零第三方依赖的纯逻辑 crate);
本工程是它的**消费者** —— 演示怎么把一套确定性模拟内核接进 Bevy。

```bash
cd games/ShadowEmpire.Bevy
cargo run --release -- 40        # 跑 40 tick,打印战况,并自检确定性
cargo test                       # 5 条集成测试
```

玩法:两军对垒的小战棋。单位看见射程内的敌人 → **发报告(走消息,会延迟)**→
同侧同伴延迟 1~3 刻得知 → 按信念开火或推进 → 结算扣血 → 阵亡即分胜负。

---

## 本样板要讲的三件事

### ① 引擎状态怎么放进 Bevy

引擎内核是**单线程确定性**的:内部共享靠 `Rc<RefCell<T>>`
(见 [`rust/PORTING.md`](../../rust/PORTING.md) 差异表 #12)。
而 Bevy 的普通 `Resource` 要求 `Send + Sync` —— `Rc` 不满足。

| 方案 | 结论 |
|---|---|
| 普通 `Resource` | **不可行** —— `Rc<RefCell<..>>` 不是 `Send` |
| `Local<T>` | **不可行** —— Bevy 的 `Local` 要求 `T: Send` |
| `NonSendMut<T>` | ✅ **本样板采用** —— 只要求 `T: 'static` |

`NonSendMut` 的代价:访问它的系统是**独占**的,Bevy 会在单线程上执行它。
这恰好就是引擎要的确定性 —— 模拟天然串行。

数据流(`plugin.rs`):

```text
  NonSendMut<SimState>   引擎 + 游戏状态的唯一持有者(非 Send)
         │ step_system 独占访问
         ▼
  SimSnapshot(普通 Res)  纯数据投影:单位快照 + tick + 统计
         │ sync_to_ecs 只读
         ▼
  Bevy ECS              UnitView 组件(x / y / hp / side / alive)
```

**引擎状态从不进入 Bevy 的普通资源** —— ECS 拿到的只是快照。
渲染层将来读 `UnitView` 画图即可,碰不到模拟内部。

### ② 判定权在游戏侧(接缝纪律 S-3)

引擎提供管道与契约,**不提供任何默认实现**。本工程实现了五件套
(`seams.rs`):

| 接缝 | 本样板的实现 | 引擎负责什么 |
|---|---|---|
| `ActionTranslator` | `BattleTranslator` | 管道:动作 → 冲击事件 |
| `ImpactResolver` | `BattleResolver` | 管道:冲击 → 结算结果 → 事实流 |
| `TargetLookup` | `UnitLookup` | 管道:int id → 目标对象 |
| `RoutePlanner` | `BattleRouter` | 管道:收件人裁决 + 在途索引 |
| `StrategicCadence` | `NeverSuspend` | 朝会/战略层的**授权** |

引擎**不认识**"单位""血量""格子""开火"这些词汇 —— 全部在游戏侧。
数值规则(射程、伤害、命中判定)也全在 `BattleResolver` 里。

### ③ 看见 ≠ 知道

这是整套机制的心脏,也是为什么需要消息系统:

```text
  真实位置 ──察觉(物理全知)──▶ 报告 ──消息(有延迟/可信度)──▶ 信念(受限)
                                                                      │
                                                                      ▼
                                                              意图(只读信念)
```

* **察觉是全知的**:观察者能看见射程内的敌人。
* **但看见 ≠ 知道**:要让同伴知道,报告必须走引擎的消息路径 ——
  于是报告有 1~3 拍延迟、可信度不同(邻敌 High / 远敌 Medium)、
  路上敌人已经动了。
* **信念只能由投递更新**:主体的 `on_perception` 是唯一入口,
  它读不到真地图。

集成测试 `belief_arrives_strictly_after_the_sighting` 把这条钉死:
**报告发出的同一 tick,信念还不存在**。

---

## 装配形状

对齐 C# 侧 `verify/ShadowEmpire.WarCore` 的同一形状(栈二):

```rust
let world    = SimWorld::new(SEED);                       // 事实流(因果日志)
let in_flight = InFlightQueue::new(world);                // 在途索引(世界史的投影)
let router   = EventRouter::new(world, in_flight, planner, SEED);   // 消息发/收
let submitter = ActionSubmitter::new();                   // 动作队列
let impact   = ImpactPipeline::new(world, translator, resolver, targets);
let registry = AgentRegistry::new(agents, &config);       // 主体注册表(id 唯一)
let loop_    = SimLoop::new(world, router, registry, submitter,
                            perception_cache, cadence, strategic, drivers, impact);
```

tick 的七段(与 C# `Battle.Step()` 同构):

| 段 | 谁做 | 本样板 |
|---|---|---|
| ① 路由 | 引擎 `RunRouting` | ✅ 到期消息交给主体(感知入口) |
| ② 察觉 | **游戏** | ✅ 目击 → 报告(走引擎消息路径) |
| ③ 世界自治 | **游戏** | ✅ 气候相位(`climate.rs`,镜像自 C# WarCore `Climate.cs`;地形/援军自治仍不做) |
| ④ 意图 | **游戏** | ✅ 每个单位按信念出一个动作 |
| ⑤ 补给/漂移 | **游戏** | ❌ 同上 |
| ⑥ 影响 | 引擎 `RunImpact` | ✅ 一批动作统一结算,全部进事实流 |
| ⑦ 衰变 | 引擎 `RunDecay` | ✅ 推进 tick |

气候与 C# 侧**同一条分域流** `(seed, "world.climate")`:同一颗种子,
两个语言必得同一串天气翻转 —— 集成测试
`climate_flip_timeline_matches_csharp_golden` 用 C# `--climate 20261027`
的输出作真值,把游戏层公式也钉成跨语言一致。

**注意**:本样板**不注册任何 `AiDriver`** —— 与 C# WarCore 同一理由:
AI 要读自己的私有信念(而不是引擎的薄视图),所以意图阶段由游戏自己驱动,
引擎的 `SimLoop` 只被用来跑 Routing / Impact / Decay 三段。
若你的 AI 只需要引擎视图,可以注册 `BuiltinAiDriver` + 行为节点,
让引擎跑完整的 `step()` 五阶段。

---

## 真相的三段切分

| 段 | 在哪 | 可变性 | 用途 |
|---|---|---|---|
| 工作集 | `GameState`(游戏侧) | 可变,就地改 | 位置 / 血量 / 信念 —— 数值规则作用于它 |
| 因果日志 | `SimWorld`(引擎) | append-only | 发生过什么 —— 回放 / 调试 / 因果链 |
| 派生视图 | `WorldView`(引擎) | 从事实流重算 | 关系 / 主体私有字段 —— 主体读它 |

引擎侧的 `WorldHistory`(栈一)在本样板未用 —— 栈二的事实流在 `SimWorld`。

---

## 依赖与构建

```toml
bevy = { version = "0.19.1", default-features = false, features = ["bevy_log", "bevy_state"] }
shadow-empire-sim = { path = "../../rust/sim" }
```

* `default-features = false` → 只拿 App / ECS / Time / Transform,
  **不拉渲染栈**(wgpu / winit / 音频 / UI 全部不进来)。本样板是 headless 的。
* `multi_threaded` 未启用 → 默认单线程执行器,与引擎的单线程确定性一致。
* 本工程是**独立 cargo workspace**(有自己的 `Cargo.lock`),
  不进 `rust/Cargo.toml` —— 引擎 crate 保持零依赖、快速 `cargo test`。

## 与 Rust 移植规约的关系

本样板在写的时候暴露了三个引擎 API 缺口,都已修掉并记入
[`rust/PORTING.md`](../../rust/PORTING.md):

* **差异表 #12** —— `SimLoop` 改持 `Rc<RefCell<EventRouter>>` /
  `Rc<RefCell<ActionSubmitter>>` 共享句柄(C# 里 `Battle` 与 `SimLoop`
  持有**同一个**对象,Rust 所有权模型需要显式共享)。
* **差异表 #13** —— `PerceptionEvent` 的载荷从两个 `Option` 收紧成
  `PerceptionBody` 枚举(栈一 = 事件 + 副本;栈二 = 消息信封)。
* **差异表 #14** —— 引擎的 `Rc<RefCell<T>>` 与 Bevy 的 `Send + Sync`
  资源要求的冲突,及 `NonSendMut` 这条出路。

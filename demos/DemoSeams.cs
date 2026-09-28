// DemoSeams.cs · ShadowEmpire.Sim.Demos · 全部接缝实现（调用方侧）
//
// 引擎**不提供任何默认实现**（README 硬约束 4/5）：下面每一个类都是 demo 自己写的。
// 少任何一个 → 构造期就 ArgumentNullException / SimConfigurationException，
// 绝不会"静默降级"到引擎自带的算法。
//
// 注入点（guide §3 的 14 个）在本文件里对应 7 个 + DemoAgent.cs 里的 1 个：
//   §3.1  IRoutePlanner        → NearestNeighborPlanner
//   §3.1  IActionTranslator    → SchemaTranslator
//   §3.2  IStrategicCadence    → DemoCadence
//   §3.2  IStrategicScheduler  → EchoStrategicScheduler
//   §3.2  IAiDriver            → TracingAiDriver(引擎 BuiltinAiDriver + 调用方节点表)
//   §3.2  ILlmCapableAgent     → DemoAgent
//   §3.3  ITargetLookup        → DemoTargets
//   §3.3  IImpactResolver      → LinearImpactResolver
//   §3.3  ITargetProfileProvider → DemoProfileProvider
//   §3.3  IDecisionCache       → 引擎 InMemoryDecisionCache（由 EchoStrategicScheduler 持有）

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Demos
{
    /// <summary>调用方结算失败（射程不足 / 目标不存在）—— 引擎会把它落成一条失败事实。</summary>
    public sealed class ImpactResolutionException : Exception
    {
        public ImpactResolutionException(string message) : base(message) { }
    }

    /// <summary>
    /// 调用方自带的"冲击上下文" —— 补上 <see cref="ImpactEvent"/> 刻意不携带的字段。
    ///
    /// <para>
    /// 引擎的 <see cref="ImpactEvent"/> 只有目标，没有**发起者**（它必须与渠道无关）。
    /// 射程判定要算"从谁打到谁"，所以 translator 记下发起者，resolver 再取回 ——
    /// 两个接缝都在调用方手里，这个传递是游戏层自己的事。
    /// </para>
    /// </summary>
    public sealed class DemoImpactContext
    {
        private readonly Dictionary<ImpactEvent, int> _actor = new Dictionary<ImpactEvent, int>();

        public void Remember(ImpactEvent impact, int actorAgentId)
        {
            if (impact == null) throw new ArgumentNullException(nameof(impact));
            _actor[impact] = actorAgentId;
        }

        public int ActorOf(ImpactEvent impact)
        {
            int id;
            if (impact != null && _actor.TryGetValue(impact, out id)) return id;
            return 0;
        }
    }

    /// <summary>一次路由裁决的留痕（调用方日志，给打印用）。</summary>
    public sealed class DemoRoute
    {
        public int From { get; set; }
        public int To { get; set; }
        public string Channel { get; set; }
        public int Distance { get; set; }
        public int DelayTicks { get; set; }
        public int ArrivesAt { get; set; }
        public TrustLevel Trust { get; set; }
    }

    // ==================================================================
    // §3.1 · IRoutePlanner
    // ==================================================================

    /// <summary>
    /// "最近邻"路由器 —— 决定**投给谁**与**什么时候到**。
    ///
    /// <para>两种渠道（游戏知识，全在调用方侧）：</para>
    /// <list type="bullet">
    ///   <item><c>herald</c>（传令）—— 诏书广播：延迟 0，可信度 High，半径 8。</item>
    ///   <item><c>courier</c>（信使）—— 通牒只投给有敌对关系的主体；
    ///         延迟 = ceil(切比雪夫距离 / 速度)，速度 = 2，可信度 Medium。</item>
    /// </list>
    /// </summary>
    public sealed class NearestNeighborPlanner : IRoutePlanner
    {
        public const int CourierSpeed = 2;
        public const int HeraldRadius = 8;
        public const int CourierRadius = 6;

        private readonly DemoScenario _scenario;
        private readonly InFlightQueue _queue;

        public NearestNeighborPlanner(DemoScenario scenario, InFlightQueue queue)
        {
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));
            if (queue == null) throw new ArgumentNullException(nameof(queue));
            _scenario = scenario;
            _queue = queue;
            Routes = new List<DemoRoute>();
        }

        /// <summary>本 tick 的裁决留痕。</summary>
        public List<DemoRoute> Routes { get; private set; }

        public IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope envelope, WorldView view)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));

            var sender = _scenario.House(envelope.From);
            if (sender == null)
                throw new SimConfigurationException(
                    "unknown sender agent " + envelope.From.ToString(CultureInfo.InvariantCulture));

            bool instant = string.Equals(envelope.Kind, "edict", StringComparison.Ordinal);
            string channel = instant ? "herald" : "courier";
            int radius = instant ? HeraldRadius : CourierRadius;

            var picks = new List<RoutedRecipient>();
            Routes.Clear();

            foreach (var h in _scenario.Houses)          // 已按 AgentId 升序
            {
                if (h.AgentId == envelope.From) continue;

                int dist = DemoScenario.Chebyshev(sender, h);
                if (dist > radius) continue;             // 不在"同区域"内

                if (!instant)
                {
                    // 通牒只投给有冲突关系的主体（demo 的路由策略）
                    var rel = view.Relation(envelope.From, h.AgentId);
                    if (rel == null || !string.Equals(rel.Kind, "hostile", StringComparison.Ordinal))
                        continue;
                }

                int delay = instant ? 0 : (dist + CourierSpeed - 1) / CourierSpeed;
                var trust = instant ? TrustLevel.High : TrustLevel.Medium;

                Routes.Add(new DemoRoute
                {
                    From = envelope.From,
                    To = h.AgentId,
                    Channel = channel,
                    Distance = dist,
                    DelayTicks = delay,
                    ArrivesAt = envelope.IssuedAt + delay,
                    Trust = trust,
                });
                picks.Add(new RoutedRecipient(h.AgentId, envelope.IssuedAt + delay, trust));
            }

            // 不静默：没有收件人是配置问题（EventRouter 也会再拦一道）
            if (picks.Count == 0)
                throw new SimConfigurationException(
                    "NearestNeighborPlanner found no recipient for kind='" + envelope.Kind +
                    "' from agent " + envelope.From.ToString(CultureInfo.InvariantCulture));

            return picks;
        }

        /// <summary>默认拉取实现 —— 转发给在途队列（引擎的 EventRouter.Deliver 走的是队列自身的 Pull）。</summary>
        public IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view)
        {
            return _queue.Pull(recipient, at);
        }
    }

    // ==================================================================
    // §3.1 · IActionTranslator
    // ==================================================================

    /// <summary>
    /// schema 翻译器 —— 把 <see cref="ResolvedAction"/>（引擎不解析的字符串载荷）
    /// 翻译成 <see cref="ImpactEvent"/>。这是**游戏知识**：哪个 schema 意味着哪种冲击。
    /// </summary>
    public sealed class SchemaTranslator : IActionTranslator
    {
        /// <summary>无需结算的 schema（纯本地决策）。</summary>
        private const string NoOp = "no_op";

        private readonly DemoScenario _scenario;
        private readonly DemoImpactContext _context;

        public SchemaTranslator(DemoScenario scenario, DemoImpactContext context)
        {
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));
            if (context == null) throw new ArgumentNullException(nameof(context));
            _scenario = scenario;
            _context = context;
            Log = new List<string>();
        }

        public List<string> Log { get; private set; }

        public ImpactEvent Translate(ResolvedAction action, WorldView view)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));

            string schema = action.Schema ?? "<null>";

            // "no_op" → null：已受理但不进结算（引擎会记 reason="no-impact"）
            if (string.Equals(schema, NoOp, StringComparison.Ordinal)) return null;

            int type = TypeOf(schema);          // 未知 schema → SimConfigurationException（不静默）
            int targetId;
            if (!DemoJson.TryReadTarget(action.Payload, out targetId))
                throw new SimConfigurationException(
                    "payload of schema '" + schema + "' has no integer \"target\": " + action.Payload);

            var actor = _scenario.House(action.AgentId);
            var target = _scenario.House(targetId);
            if (actor == null || target == null)
                throw new SimConfigurationException(
                    "translate: unknown agent " + action.AgentId.ToString(CultureInfo.InvariantCulture) +
                    " → " + targetId.ToString(CultureInfo.InvariantCulture));

            // 距离衰减：Intensity = 100 - 10 × 切比雪夫距离，钳到 [20, 100]
            int dist = DemoScenario.Chebyshev(actor, target);
            int intensity = 100 - 10 * dist;
            if (intensity < 20) intensity = 20;
            if (intensity > 100) intensity = 100;

            var impact = new ImpactEvent
            {
                Type = type,
                TargetFaction = 0,
                TargetNationId = targetId.ToString(CultureInfo.InvariantCulture),
                Intensity = intensity,
                Source = action.AgentId == 1 ? EventSource.Player : EventSource.ThirdParty,
                TickNumber = view == null ? 0 : view.At,
                Description = actor.Name + " → " + target.Name + " (" + schema + ", dist=" +
                    dist.ToString(CultureInfo.InvariantCulture) + ")",
            };

            // ImpactEvent 刻意不带发起者 —— 调用方自己记一笔（见 DemoImpactContext）
            _context.Remember(impact, action.AgentId);

            Log.Add(string.Format(CultureInfo.InvariantCulture,
                "translate {0} by agent{1} → type={2} target=#{3} Intensity={4} (dist={5})",
                schema, action.AgentId, type, targetId, intensity, dist));

            return impact;
        }

        private static int TypeOf(string schema)
        {
            // ImpactEvent.Type 是 int 协议字段（枚举序），语义在游戏层：
            //   2 = Coup / 6 = ExternalPressure / 8 = MilitaryManeuver
            switch (schema)
            {
                case "edict.v1":
                case "ultimatum.v1":
                case "counter_attack":
                    return 6;
                case "levy.v1":
                case "muster.v1":
                    return 8;
                default:
                    throw new SimConfigurationException(
                        "SchemaTranslator has no mapping for schema '" + schema + "'");
            }
        }
    }

    // ==================================================================
    // §3.3 · ITargetLookup
    // ==================================================================

    /// <summary>int agentId → <see cref="ITarget"/>。引擎只做整数解析。</summary>
    public sealed class DemoTargets : ITargetLookup
    {
        private readonly Dictionary<int, ITarget> _map = new Dictionary<int, ITarget>();

        public DemoTargets(DemoScenario scenario)
        {
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));
            foreach (var h in scenario.Houses)             // 已按 AgentId 升序
                _map[h.AgentId] = new DemoTarget(h.AgentId, h.Name);
            Count = _map.Count;
        }

        public int Count { get; private set; }

        public ITarget Get(int agentId)
        {
            ITarget t;
            return _map.TryGetValue(agentId, out t) ? t : null;
        }
    }

    // ==================================================================
    // §3.3 · IImpactResolver
    // ==================================================================

    /// <summary>
    /// 线性结算器 —— <b>成败判定权在游戏层</b>（引擎只提供管道）。
    ///
    /// <para>
    /// 规则：切比雪夫距离 &gt; <see cref="WeaponRange"/> → <b>抛异常</b>。
    /// 引擎的 ImpactPipeline 会捕获它，把该动作记成
    /// <c>ActionResolvedFact(succeeded:false)</c>，并继续结算整批 —— 不中断、不静默。
    /// </para>
    ///
    /// <para>
    /// （<see cref="ImpactResult"/> 没有"失败"态，失败只能以异常表达 ——
    /// 这正是引擎文档里"调用方抛错 → 该动作失败"那条路径。）
    /// </para>
    /// </summary>
    public sealed class LinearImpactResolver : IImpactResolver
    {
        public const float WeaponRange = 4f;

        private readonly DemoScenario _scenario;
        private readonly DemoImpactContext _context;

        public LinearImpactResolver(DemoScenario scenario, DemoImpactContext context)
        {
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));
            if (context == null) throw new ArgumentNullException(nameof(context));
            _scenario = scenario;
            _context = context;
            Calls = 0;
        }

        public int Calls { get; private set; }

        public ImpactResult ApplyImpact(ITarget nation, ImpactEvent impact)
        {
            Calls++;
            if (nation == null || impact == null)
                throw new ImpactResolutionException("resolver got null nation/impact");

            int targetId;
            if (!int.TryParse(nation.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out targetId))
                throw new ImpactResolutionException("target id '" + nation.Id + "' is not an integer");

            int actorId = _context.ActorOf(impact);
            var actor = _scenario.House(actorId);
            var target = _scenario.House(targetId);
            if (actor == null || target == null)
                throw new ImpactResolutionException(
                    "unknown actor/target " + actorId.ToString(CultureInfo.InvariantCulture) +
                    "/" + targetId.ToString(CultureInfo.InvariantCulture));

            float dist = DemoScenario.Chebyshev(actor, target);
            if (dist > WeaponRange)
                throw new ImpactResolutionException(string.Format(CultureInfo.InvariantCulture,
                    "out of range: {0}→{1} dist={2} > range={3}",
                    actor.Name, target.Name, dist, WeaponRange));

            // 净倾向变化 = Intensity / 25 - 2（线性）；正数记 hawk，负数记 dove
            // —— 保证每次成功结算只产生 1 条 StateChangedFact。
            //
            // 注意：hawk / dove 这两个字段名是 **demo 自己的词汇**。引擎不认识它们，
            // 只是把 Changes 的键原样写进世界史（ImpactResult 的通用化见 2026-09 留痕）。
            float shift = impact.Intensity / 25f - 2f;

            var result = new ImpactResult
            {
                NationName = target.Name,
                Type = impact.Type,
                Verdict = string.Format(CultureInfo.InvariantCulture,
                    "{0}→{1} dist={2} intensity={3}", actor.Name, target.Name, dist, impact.Intensity),
                Outcome = shift > 0f ? "更鹰派" : (shift < 0f ? "转向妥协" : "无变化"),
                Prototype = "demo.v1",
            };

            if (shift >= 0f)
            {
                float before = _scenario.HawkOf(targetId);
                _scenario.AddHawk(targetId, shift);
                result.Changes = new[]
                {
                    new FieldChange("hawk", before, before + shift),
                    new FieldChange("dove", _scenario.DoveOf(targetId), _scenario.DoveOf(targetId)),
                };
            }
            else
            {
                float magnitude = -shift;
                float before = _scenario.DoveOf(targetId);
                _scenario.AddDove(targetId, magnitude);
                result.Changes = new[]
                {
                    new FieldChange("dove", before, before + magnitude),
                    new FieldChange("hawk", _scenario.HawkOf(targetId), _scenario.HawkOf(targetId)),
                };
            }

            return result;
        }
    }

    // ==================================================================
    // §3.3 · ITargetProfileProvider
    // ==================================================================

    /// <summary>
    /// 目标画像提供者 —— "画像由什么字段构成"是游戏知识，引擎不猜。
    /// demo 的画像 = 关系标签 + 战力资源档（后者由 WorldView.AgentField 投影而来）。
    /// </summary>
    public sealed class DemoProfileProvider : ITargetProfileProvider
    {
        private readonly DemoScenario _scenario;

        public DemoProfileProvider(DemoScenario scenario)
        {
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));
            _scenario = scenario;
            Builds = 0;
        }

        public int Builds { get; private set; }

        public TargetProfile Build(int observerId, int targetId, WorldView view)
        {
            Builds++;
            if (view == null) return null;

            var rel = view.Relation(observerId, targetId);
            if (rel == null) return null;                 // 无记录 → 无画像（引擎据此跳过）

            var fields = new SortedDictionary<string, PayloadRef>();   // 显式稳定排序
            var pf = view.AgentField(targetId, "power");
            if (pf.SizeBytes != 0) fields["power"] = pf;
            else fields["power"] = DemoScenario.PowerField(_scenario.House(targetId));

            return new TargetProfile
            {
                TargetId = targetId,
                Relation = rel.Kind,
                Fields = fields,
                RecentHistory = "最近互动：见世界史 ActionResolvedFact（by agent" +
                    observerId.ToString(CultureInfo.InvariantCulture) + " → agent" +
                    targetId.ToString(CultureInfo.InvariantCulture) + "）",
            };
        }
    }

    // ==================================================================
    // §3.2 · IStrategicCadence
    // ==================================================================

    /// <summary>
    /// 战略节奏 —— "多久跑一次战略、哪些主体值得跑"由游戏制作者注入，引擎不写死。
    ///
    /// <para>
    /// demo：每 <see cref="StrategicIntervalTicks"/> = 7 tick 一次战略 tick，
    /// 该 tick 挂起开朝会；战力 &gt; <see cref="PowerThreshold"/> 的主体才值得跑 LLM。
    /// </para>
    /// </summary>
    public sealed class DemoCadence : IStrategicCadence
    {
        public const int PowerThreshold = 70;

        private readonly DemoScenario _scenario;

        public DemoCadence(DemoScenario scenario)
        {
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));
            _scenario = scenario;
        }

        public int StrategicIntervalTicks { get { return 7; } }

        public bool IsPlayerSuspended(int tick)
        {
            return IsStrategicTick(tick);
        }

        public bool ShouldRunStrategic(int agentId, WorldView view)
        {
            var h = _scenario.House(agentId);
            if (h == null) return false;
            return h.Power > PowerThreshold;
        }

        // C# 9：接口默认实现不会被类继承 —— 必须显式转发
        public bool IsStrategicTick(int tick)
        {
            if (StrategicIntervalTicks <= 0)
                throw new SimConfigurationException(
                    "StrategicIntervalTicks must be positive, got " +
                    StrategicIntervalTicks.ToString(CultureInfo.InvariantCulture));

            return tick % StrategicIntervalTicks == 0;
        }
    }

    // ==================================================================
    // §3.2 · IStrategicScheduler
    // ==================================================================

    /// <summary>
    /// 回声战略调度器 —— **不调任何模型**（demo v1 不接 LLamaSharp）。
    ///
    /// <para>
    /// 它证明的是"接缝装得对"：<see cref="SimLoop.SuspendForCouncil"/> 会
    /// <b>同步</b> 调一次 <see cref="RunAsync"/>（不等玩家），返回的 Task 之后才 await。
    /// demo 故意在方法体里先记录再 <c>await Task.Yield()</c> ——
    /// 于是"SuspendForCouncil 返回时 RunAsync 已经被调用过"成为可断言的事实。
    /// </para>
    ///
    /// <para>
    /// v2 接 LLM 时，只需把本类换成 <c>LlmDecisionDriverBase</c> 的调用方派生类，
    /// 其余 13 个注入点与全部引擎代码不动。
    /// </para>
    /// </summary>
    public sealed class EchoStrategicScheduler : IStrategicScheduler
    {
        private readonly DemoScenario _scenario;
        private readonly ITargetProfileProvider _profiles;
        private readonly IDecisionCache _cache;

        public EchoStrategicScheduler(DemoScenario scenario,
                                      ITargetProfileProvider profiles, IDecisionCache cache)
        {
            if (scenario == null) throw new ArgumentNullException(nameof(scenario));
            if (profiles == null) throw new ArgumentNullException(nameof(profiles));
            if (cache == null) throw new ArgumentNullException(nameof(cache));
            _scenario = scenario;
            _profiles = profiles;
            _cache = cache;

            Candidates = new List<int>();
            Trace = new List<string>();
        }

        public int CallCount { get; private set; }

        /// <summary>本次候选主体（引擎已按 id 升序）。</summary>
        public List<int> Candidates { get; private set; }

        /// <summary>Yield 之后才产生的日志（主线程在 await 之后再读，不会并发写）。</summary>
        public List<string> Trace { get; private set; }

        public async Task<IReadOnlyDictionary<int, IReadOnlyList<ResolvedAction>>> RunAsync(
            IReadOnlyList<IAgent> candidates, SimWorld world, CancellationToken ct)
        {
            CallCount++;

            Candidates.Clear();
            Trace.Clear();

            // ---- 同步段：SuspendForCouncil 返回前必须已经跑过这里 ----
            foreach (var a in candidates) Candidates.Add(a.Id);

            // 让返回的 Task 真的是"未完成"，从而证明它是同步发起、不是后台线程
            await Task.Yield();

            // ---- 异步段：只写本对象自己的集合，不碰调用方日志（避免与主线程并发）----
            ct.ThrowIfCancellationRequested();

            var result = new SortedDictionary<int, IReadOnlyList<ResolvedAction>>();
            var view = world.View;

            foreach (var a in candidates)                 // 已按 id 升序
            {
                ct.ThrowIfCancellationRequested();

                var systemPrompt = RenderSystemPrompt(a.Id);
                var userPrompt = RenderUserPrompt(a.Id, view);
                var key = DecisionCacheKeys.Build(world.WorldSeed, a.Id, world.CurrentTick,
                    view.ComputeHash(), systemPrompt, userPrompt);

                IReadOnlyList<ResolvedAction> actions;
                bool hit = _cache.TryGet(key, out actions);
                Trace.Add(string.Format(CultureInfo.InvariantCulture,
                    "  [调度] agent{0} {1}: view=0x{2:X16} prompt=0x{3:X16} → {4}",
                    a.Id, hit ? "缓存命中" : "缓存未命中", key.ViewHash, key.PromptHash, systemPrompt));

                if (!hit)
                {
                    actions = Echo(a.Id);
                    _cache.Put(key, actions);
                    foreach (var act in actions)
                        Trace.Add(string.Format(CultureInfo.InvariantCulture,
                            "  [调度] agent{0} 产出 {1} → target #{2}",
                            a.Id, act.Schema, ExtractTarget(act)));
                }
                result[a.Id] = actions;
            }

            return result;
        }

        private string RenderSystemPrompt(int agentId)
        {
            return "你是 [" + _scenario.NameOf(agentId) + "] 的执政官。输出 </actions> 包裹的动作列表。";
        }

        private string RenderUserPrompt(int agentId, WorldView view)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("朝会 tick=").Append(view.At.ToString(CultureInfo.InvariantCulture));

            // 目标画像走 DisposableTargetProfileCache（一次性，世界哈希一变即作废）
            var cache = new DisposableTargetProfileCache(_profiles, view);
            foreach (var other in _scenario.Houses)      // 已按 AgentId 升序
            {
                if (other.AgentId == agentId) continue;
                var profile = cache.Build(agentId, other.AgentId, view);
                if (profile == null) continue;            // 无关系记录 → 无画像

                sb.Append("; [").Append(other.Name).Append("] rel=").Append(profile.Relation);
                PayloadRef power;
                if (profile.Fields != null && profile.Fields.TryGetValue("power", out power))
                    sb.Append(" power=").Append(
                        BitConverter.Int32BitsToSingle((int)power.ContentId)
                            .ToString("0.##", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        /// <summary>回声决策 —— 固定的"政令"，纯规则、零模型。</summary>
        private IReadOnlyList<ResolvedAction> Echo(int agentId)
        {
            if (agentId == 2)
            {
                return new[]
                {
                    new ResolvedAction { AgentId = 2, Schema = "muster.v1",  Payload = DemoJson.Target(3) },
                    new ResolvedAction { AgentId = 2, Schema = "levy.v1",   Payload = DemoJson.Target(1) },
                };
            }
            if (agentId == 3)
            {
                return new[]
                {
                    new ResolvedAction { AgentId = 3, Schema = "counter_attack", Payload = DemoJson.Target(2) },
                    new ResolvedAction { AgentId = 3, Schema = "muster.v1",      Payload = DemoJson.Target(1) },
                };
            }
            throw new SimConfigurationException(
                "EchoStrategicScheduler has no script for agent " +
                agentId.ToString(CultureInfo.InvariantCulture));
        }

        private static int ExtractTarget(ResolvedAction action)
        {
            int id;
            return DemoJson.TryReadTarget(action.Payload, out id) ? id : -1;
        }
    }
}

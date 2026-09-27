using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 一次被选中的战略意图（引擎 → 工厂的载荷）。
    /// 引擎决定「对谁、哪种、多强」；工厂据此决定决议长什么样。
    /// </summary>
    public sealed class StrategicIntent
    {
        public StrategyKind Kind { get; set; }
        public string SelfId { get; set; }

        /// <summary>报复/反间对象，或结盟对象。</summary>
        public string TargetId { get; set; }

        /// <summary>反间时携带的计策族。</summary>
        public string SchemeFamily { get; set; }

        /// <summary>驱动强度（仇分 / 次数 / 结盟倾向）。</summary>
        public double Strength { get; set; }

        /// <summary>命中的阈值。</summary>
        public double Threshold { get; set; }

        /// <summary>意图产生的绝对 tick。</summary>
        public int Tick { get; set; }
    }

    /// <summary>
    /// 决议工厂接缝（游戏层实现）：按意图构造 <see cref="Resolution"/>。
    /// 工厂负责 EventType / Secrecy / ScheduledTick 延迟 / Targets / Conditions；
    /// 引擎随后补 CauseIds 并提交。
    /// </summary>
    public interface IResolutionFactory
    {
        Resolution Build(StrategicIntent intent);
    }

    /// <summary>
    /// 自治势力主体（引擎侧通用实现）。
    ///
    /// <para>
    /// 数据流：<see cref="OnPerception"/> 收投递 → <see cref="TickIntent"/> 内解读入账 →
    /// 阈值 + 概率 + 冷却 + 在途去重 闸门 → <see cref="EventEngine.SubmitResolution"/>
    /// 走与玩家完全相同的管道。
    /// </para>
    ///
    /// <para>
    /// <b>公理保证</b>：构造参数不含 WorldState / Reader —— 主体物理上无法偷看；
    /// 随机只走 <c>agent.&lt;factionId&gt;</c> 分域流 —— 同 seed 可复现。
    /// </para>
    /// </summary>
    public sealed class AutonomousFactionAgent : IAgent, ITickAwareAgent
    {
        private readonly int _id;
        private readonly string _factionId;
        private readonly EventEngine _engine;
        private readonly IPerceptionInterpreter _interpreter;
        private readonly IResolutionFactory _factory;
        private readonly AutonomyTuning _tuning;
        private readonly PerceptionLedger _ledger;

        private readonly List<PerceptionEvent> _perceptions = new List<PerceptionEvent>();
        private int _cursor;
        private int _nowTick;

        /// <summary>key → 冷却解除 tick（nowTick &lt; 解除 tick 时仍冷却）。</summary>
        private readonly Dictionary<string, int> _cooldownUntil = new Dictionary<string, int>();

        /// <summary>key → 在途计划态 id（防同一意图反复提交）。</summary>
        private readonly Dictionary<string, int> _openIntents = new Dictionary<string, int>();

        public AutonomousFactionAgent(
            int id,
            string factionId,
            int worldSeed,
            EventEngine engine,
            IPerceptionInterpreter interpreter,
            IResolutionFactory factory,
            AutonomyTuning tuning)
        {
            if (string.IsNullOrEmpty(factionId))
                throw new ArgumentException("factionId 不得为空", nameof(factionId));

            _id = id;
            _factionId = factionId;
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _interpreter = interpreter ?? throw new ArgumentNullException(nameof(interpreter));
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _tuning = tuning ?? throw new ArgumentNullException(nameof(tuning));

            _ledger = new PerceptionLedger(factionId);
            Catalog = new BehaviorCatalog();
            RngStream = new SimRNG(worldSeed, "agent." + factionId);
        }

        public string FactionId { get { return _factionId; } }

        public int Id { get { return _id; } }
        public AgentLayer Layer { get { return AgentLayer.Faction; } }
        public BehaviorCatalog Catalog { get; private set; }
        public SimRNG RngStream { get; private set; }
        public float FactionHawkInfluence { get; set; }
        public float FactionDoveInfluence { get; set; }

        /// <summary>已提交决议（观察口 · 含被引擎配额拒绝的提交尝试）。</summary>
        public List<Resolution> Submitted { get; } = new List<Resolution>();

        /// <summary>决策流水（人类可读 · 不参与判定 · 供复盘 P4）。</summary>
        public List<string> DecisionLog { get; } = new List<string>();

        public void OnTick(int tick)
        {
            _nowTick = tick;
        }

        public void OnPerception(PerceptionEvent evt)
        {
            if (evt != null) _perceptions.Add(evt);
        }

        /// <summary>
        /// 相位 2 · 意图：新感知入账 → 固定优先级评估
        /// （报复 &gt; 反间 &gt; 结盟），受每 tick 提交上限约束。
        /// </summary>
        public void TickIntent(int tick)
        {
            IngestNewPerceptions();

            int fired = 0;
            Evaluate(
                StrategyKind.Retaliate,
                _ledger.GrudgeCandidates(_nowTick, _tuning),
                _tuning.RetaliateThreshold,
                ref fired);

            Evaluate(
                StrategyKind.CounterScheme,
                _ledger.PatternCandidates(_nowTick, _tuning),
                _tuning.CounterSchemeRepeatsRequired,
                ref fired);

            Evaluate(
                StrategyKind.FormAlliance,
                _ledger.AllianceCandidates(_nowTick, _tuning),
                _tuning.AllianceThreshold,
                ref fired);
        }

        // ====================================================================
        // 感知入账
        // ====================================================================

        private void IngestNewPerceptions()
        {
            for (int i = _cursor; i < _perceptions.Count; i++)
            {
                var ev = _perceptions[i].Payload as OccurredEvent;
                if (ev == null) continue;

                var sig = _interpreter.Interpret(ev, _factionId);
                if (sig == null) continue;

                if (sig.EventId == 0) sig.EventId = ev.Id;
                if (sig.Tick == 0) sig.Tick = ev.TOccur;

                _ledger.Apply(sig, _tuning, Math.Max(_nowTick, ev.TOccur));
            }
            _cursor = _perceptions.Count;
        }

        // ====================================================================
        // 策略评估
        // ====================================================================

        private void Evaluate(
            StrategyKind kind,
            List<LedgerCandidate> candidates,
            double threshold,
            ref int fired)
        {
            // 稳定序：强度降序 → 对方 id 序 → 计策族序（禁依赖字典枚举序）
            candidates.Sort((a, b) =>
            {
                int byStrength = b.Strength.CompareTo(a.Strength);
                if (byStrength != 0) return byStrength;
                int bySubject = string.CompareOrdinal(a.Subject ?? "", b.Subject ?? "");
                if (bySubject != 0) return bySubject;
                return string.CompareOrdinal(a.SchemeFamily ?? "", b.SchemeFamily ?? "");
            });

            for (int i = 0; i < candidates.Count; i++)
            {
                if (fired >= _tuning.MaxSubmissionsPerTick) return;

                var cand = candidates[i];
                if (cand.Strength < threshold) return;   // 已按强度降序：后面的都不够

                string key = CooldownKey(kind, cand);
                if (IsCooling(key)) continue;
                if (IsIntentStillOpen(key)) continue;

                double prob = FireProbability(kind, cand.Strength, threshold);
                if (RngStream.NextFloat(0f, 1f) >= prob)
                {
                    DecisionLog.Add("T" + _nowTick + " · " + kind + " → " + cand.Subject
                        + " 强度 " + cand.Strength.ToString("F2") + " 过阈值但未动手(p="
                        + prob.ToString("F2") + ")");
                    continue;
                }

                var intent = new StrategicIntent
                {
                    Kind = kind,
                    SelfId = _factionId,
                    TargetId = cand.Subject,
                    SchemeFamily = cand.SchemeFamily,
                    Strength = cand.Strength,
                    Threshold = threshold,
                    Tick = _nowTick,
                };

                var resolution = _factory.Build(intent);
                if (resolution == null) continue;

                MergeCauseIds(resolution, cand.EventIds);

                var pending = _engine.SubmitResolution(resolution);

                Submitted.Add(resolution);
                fired++;
                _cooldownUntil[key] = _nowTick + CooldownTicks(kind);
                if (pending != null) _openIntents[key] = pending.Id;

                DecisionLog.Add("T" + _nowTick + " · " + kind + " → " + cand.Subject
                    + "（强度 " + cand.Strength.ToString("F2") + "）"
                    + (pending == null ? " · 引擎未产出计划态" : " · 已入计划态"));
            }
        }

        private double FireProbability(StrategyKind kind, double strength, double threshold)
        {
            double min, max, saturateAt;
            switch (kind)
            {
                case StrategyKind.Retaliate:
                    min = _tuning.RetaliateMinProb;
                    max = _tuning.RetaliateMaxProb;
                    saturateAt = _tuning.RetaliateSaturateAt;
                    break;
                case StrategyKind.CounterScheme:
                    min = _tuning.CounterSchemeMinProb;
                    max = _tuning.CounterSchemeMaxProb;
                    saturateAt = _tuning.CounterSchemeSaturateAt;
                    break;
                default:
                    min = _tuning.AllianceMinProb;
                    max = _tuning.AllianceMaxProb;
                    saturateAt = _tuning.AllianceSaturateAt;
                    break;
            }

            double t = saturateAt <= 0.0 ? 1.0 : (strength - threshold) / saturateAt;
            if (t < 0.0) t = 0.0;
            if (t > 1.0) t = 1.0;

            double p = min + (max - min) * t;
            if (p < 0.0) p = 0.0;
            if (p > 1.0) p = 1.0;
            return p;
        }

        // ====================================================================
        // 闸门工具
        // ====================================================================

        private bool IsCooling(string key)
        {
            int until;
            return _cooldownUntil.TryGetValue(key, out until) && _nowTick < until;
        }

        private bool IsIntentStillOpen(string key)
        {
            int pendingId;
            if (!_openIntents.TryGetValue(key, out pendingId)) return false;

            var pending = _engine.GetPending(pendingId);
            if (pending == null || pending.IsTerminal)
            {
                _openIntents.Remove(key);
                return false;
            }
            return true;
        }

        private int CooldownTicks(StrategyKind kind)
        {
            switch (kind)
            {
                case StrategyKind.Retaliate: return _tuning.RetaliateCooldownTicks;
                case StrategyKind.CounterScheme: return _tuning.CounterSchemeCooldownTicks;
                default: return _tuning.AllianceCooldownTicks;
            }
        }

        private static string CooldownKey(StrategyKind kind, LedgerCandidate cand)
        {
            if (kind == StrategyKind.CounterScheme)
                return kind + "|" + cand.Subject + "|" + (cand.SchemeFamily ?? string.Empty);
            return kind + "|" + cand.Subject;
        }

        private static void MergeCauseIds(Resolution r, List<int> driverEventIds)
        {
            if (driverEventIds == null) return;
            for (int i = 0; i < driverEventIds.Count; i++)
            {
                int id = driverEventIds[i];
                if (id <= 0) continue;
                if (r.CauseIds == null) r.CauseIds = new List<int>();
                if (!r.CauseIds.Contains(id)) r.CauseIds.Add(id);
            }
        }
    }
}

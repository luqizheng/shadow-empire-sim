using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 一条被解读后的感知（引擎中立）。游戏层经 <see cref="IPerceptionInterpreter"/>
    /// 把投递事件翻译成本形态；账本只认它，永远不直接读 <see cref="OccurredEvent"/>。
    /// </summary>
    public sealed class PerceptionSignal
    {
        /// <summary>来源事件 id（供证据链）。</summary>
        public int EventId { get; set; }

        /// <summary>事件发生 tick。</summary>
        public int Tick { get; set; }

        /// <summary>发起方 id（谁干的）。</summary>
        public string InitiatorId { get; set; }

        /// <summary>与本势力的利害关系。</summary>
        public SignalRelation Relation { get; set; }

        /// <summary><see cref="SignalRelation.HarmedOther"/> 时的受害方 id。</summary>
        public string OtherSubjectId { get; set; }

        /// <summary>游戏定义的计策族（如 force / intrigue）；反间按它分组。</summary>
        public string SchemeFamily { get; set; }

        /// <summary>严重度 0..1。</summary>
        public double Severity { get; set; }
    }

    /// <summary>
    /// 感知解读接缝（游戏层实现，沿 IImpactResolver / ITargetStateProvider 模式）。
    /// 引擎不认识事件类型字符串，也不知道什么算"伤害"。
    /// </summary>
    public interface IPerceptionInterpreter
    {
        /// <summary>解读一条投递事件。返回 null = 无可解读内容，账本忽略。</summary>
        PerceptionSignal Interpret(OccurredEvent ev, string selfId);
    }

    /// <summary>账本给出的一个候选（对方 + 当前强度 + 驱动事件）。</summary>
    public sealed class LedgerCandidate
    {
        public string Subject { get; set; }
        public string SchemeFamily { get; set; }
        public double Strength { get; set; }
        public List<int> EventIds { get; set; } = new List<int>();
    }

    /// <summary>
    /// 感知账本（自治体私有记忆）：记仇 / 计策模式 / 共同威胁三类账。
    ///
    /// <para>
    /// <b>纯函数式累积</b：输入只有 <see cref="PerceptionSignal"/>，同序列信号 +
    /// 同 tuning 必产生同账本 —— 确定性重放的基础。衰减用半衰期，
    /// 同一方多次伤害的增量边际递减。
    /// </para>
    /// </summary>
    public sealed class PerceptionLedger
    {
        private sealed class DecayingScore
        {
            public double Raw;
            public int AnchorTick;
        }

        private sealed class GrudgeRecord
        {
            public readonly DecayingScore Score = new DecayingScore();
            public int Count;
            public readonly List<int> EventIds = new List<int>();
        }

        private sealed class PatternRecord
        {
            public readonly List<int> Ticks = new List<int>();
            public readonly List<int> EventIds = new List<int>();
        }

        private sealed class ThreatRecord
        {
            public readonly DecayingScore Score = new DecayingScore();
            public readonly List<int> EventIds = new List<int>();
        }

        private readonly string _self;

        private readonly Dictionary<string, GrudgeRecord> _grudges =
            new Dictionary<string, GrudgeRecord>();

        private readonly Dictionary<(string initiator, string family), PatternRecord> _patterns =
            new Dictionary<(string, string), PatternRecord>();

        private readonly Dictionary<string, ThreatRecord> _threatToMe =
            new Dictionary<string, ThreatRecord>();

        private readonly Dictionary<(string thirdParty, string other), ThreatRecord> _threatToOther =
            new Dictionary<(string, string), ThreatRecord>();

        public PerceptionLedger(string selfId)
        {
            _self = selfId;
        }

        // ====================================================================
        // 入账
        // ====================================================================

        /// <summary>应用一条信号（调用方保证按感知顺序）。</summary>
        public void Apply(PerceptionSignal s, AutonomyTuning tuning, int nowTick)
        {
            if (s == null || string.IsNullOrEmpty(s.InitiatorId)) return;
            if (string.Equals(s.InitiatorId, _self, StringComparison.Ordinal)) return; // 自己不入自己的账

            double severity = Clamp01(s.Severity);

            switch (s.Relation)
            {
                case SignalRelation.HarmedMe:
                    AddGrudge(s, severity, tuning, nowTick);
                    AddThreat(_threatToMe, s.InitiatorId, s.EventId, severity, tuning, nowTick);
                    AddPattern(s, s.EventId, nowTick);
                    break;

                case SignalRelation.HarmedOther:
                    if (!string.IsNullOrEmpty(s.OtherSubjectId)
                        && !string.Equals(s.OtherSubjectId, _self, StringComparison.Ordinal))
                    {
                        AddThreat(
                            _threatToOther,
                            (s.InitiatorId, s.OtherSubjectId),
                            s.EventId, severity, tuning, nowTick);
                    }
                    break;
            }
        }

        private void AddGrudge(PerceptionSignal s, double severity, AutonomyTuning t, int nowTick)
        {
            GrudgeRecord rec;
            if (!_grudges.TryGetValue(s.InitiatorId, out rec))
            {
                rec = new GrudgeRecord();
                rec.Score.AnchorTick = nowTick;
                _grudges[s.InitiatorId] = rec;
            }

            // 先把旧账折到当前 tick，再加本次；本次增量按已发生次数边际递减
            double oldEffective = rec.Score.Raw
                * DecayFactor(nowTick - rec.Score.AnchorTick, t.GrudgeHalflifeTicks);
            double diminishing = Math.Pow(t.GrudgeDiminishingPerHit, rec.Count);
            rec.Score.Raw = oldEffective + severity * diminishing;
            rec.Score.AnchorTick = nowTick;
            rec.Count++;
            rec.EventIds.Add(s.EventId);
        }

        private void AddPattern(PerceptionSignal s, int eventId, int nowTick)
        {
            var key = (s.InitiatorId, s.SchemeFamily ?? string.Empty);
            PatternRecord rec;
            if (!_patterns.TryGetValue(key, out rec))
            {
                rec = new PatternRecord();
                _patterns[key] = rec;
            }
            rec.Ticks.Add(nowTick);
            rec.EventIds.Add(eventId);
        }

        private static void AddThreat(
            Dictionary<string, ThreatRecord> map, string key,
            int eventId, double severity, AutonomyTuning t, int nowTick)
        {
            ThreatRecord rec;
            if (!map.TryGetValue(key, out rec))
            {
                rec = new ThreatRecord();
                rec.Score.AnchorTick = nowTick;
                map[key] = rec;
            }
            rec.Score.Raw = rec.Score.Raw
                    * DecayFactor(nowTick - rec.Score.AnchorTick, t.ThreatHalflifeTicks)
                + severity;
            rec.Score.AnchorTick = nowTick;
            rec.EventIds.Add(eventId);
        }

        private static void AddThreat(
            Dictionary<(string, string), ThreatRecord> map, (string, string) key,
            int eventId, double severity, AutonomyTuning t, int nowTick)
        {
            ThreatRecord rec;
            if (!map.TryGetValue(key, out rec))
            {
                rec = new ThreatRecord();
                rec.Score.AnchorTick = nowTick;
                map[key] = rec;
            }
            rec.Score.Raw = rec.Score.Raw
                    * DecayFactor(nowTick - rec.Score.AnchorTick, t.ThreatHalflifeTicks)
                + severity;
            rec.Score.AnchorTick = nowTick;
            rec.EventIds.Add(eventId);
        }

        // ====================================================================
        // 候选查询（强度按 nowTick 折算）
        // ====================================================================

        /// <summary>报复候选：有效仇分（不做阈值过滤，过滤归决策层）。</summary>
        public List<LedgerCandidate> GrudgeCandidates(int nowTick, AutonomyTuning t)
        {
            var list = new List<LedgerCandidate>();
            foreach (var kv in _grudges)
            {
                double strength = kv.Value.Score.Raw
                    * DecayFactor(nowTick - kv.Value.Score.AnchorTick, t.GrudgeHalflifeTicks);
                list.Add(new LedgerCandidate
                {
                    Subject = kv.Key,
                    Strength = strength,
                    EventIds = new List<int>(kv.Value.EventIds),
                });
            }
            return list;
        }

        /// <summary>反间候选：窗口内重复计策次数。</summary>
        public List<LedgerCandidate> PatternCandidates(int nowTick, AutonomyTuning t)
        {
            var list = new List<LedgerCandidate>();
            foreach (var kv in _patterns)
            {
                PruneWindow(kv.Value, nowTick, t.PatternWindowTicks);
                list.Add(new LedgerCandidate
                {
                    Subject = kv.Key.initiator,
                    SchemeFamily = kv.Key.family,
                    Strength = kv.Value.Ticks.Count,
                    EventIds = new List<int>(kv.Value.EventIds),
                });
            }
            return list;
        }

        /// <summary>
        /// 结盟候选：对每个"我见过其受害"的另一方，倾向 = Σ min(双方所受第三方威胁)。
        /// </summary>
        public List<LedgerCandidate> AllianceCandidates(int nowTick, AutonomyTuning t)
        {
            var others = new HashSet<string>();
            foreach (var key in _threatToOther.Keys) others.Add(key.other);

            var list = new List<LedgerCandidate>();
            foreach (var other in others)
            {
                double affinity = 0.0;
                var driverEvents = new List<int>();

                foreach (var tpKv in _threatToMe)
                {
                    ThreatRecord otherRec;
                    if (!_threatToOther.TryGetValue((tpKv.Key, other), out otherRec)) continue;

                    double mine = tpKv.Value.Score.Raw
                        * DecayFactor(nowTick - tpKv.Value.Score.AnchorTick, t.ThreatHalflifeTicks);
                    double theirs = otherRec.Score.Raw
                        * DecayFactor(nowTick - otherRec.Score.AnchorTick, t.ThreatHalflifeTicks);

                    affinity += Math.Min(mine, theirs);
                    driverEvents.AddRange(otherRec.EventIds);
                    driverEvents.AddRange(tpKv.Value.EventIds);
                }

                list.Add(new LedgerCandidate
                {
                    Subject = other,
                    Strength = affinity * t.AllianceAffinityFactor,
                    EventIds = Dedup(driverEvents),
                });
            }
            return list;
        }

        // ====================================================================
        // 内部工具
        // ====================================================================

        private static void PruneWindow(PatternRecord rec, int nowTick, int windowTicks)
        {
            int cutoff = nowTick - windowTicks;
            int remove = 0;
            while (remove < rec.Ticks.Count && rec.Ticks[remove] < cutoff) remove++;
            if (remove > 0)
            {
                rec.Ticks.RemoveRange(0, remove);
                rec.EventIds.RemoveRange(0, remove);
            }
        }

        /// <summary>
        /// 半衰期衰减因子。0/负半衰期 = 永不衰减。
        /// 连续半衰期需要指数函数（确定性 · IEEE），与"整数 tick 加法禁 Math.Pow"
        /// 所约束的 tick 运算不是同一类问题。
        /// </summary>
        private static double DecayFactor(int deltaTicks, int halflifeTicks)
        {
            if (halflifeTicks <= 0 || deltaTicks <= 0) return 1.0;
            return Math.Pow(0.5, (double)deltaTicks / halflifeTicks);
        }

        private static double Clamp01(double v)
        {
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }

        private static List<int> Dedup(List<int> source)
        {
            var seen = new HashSet<int>();
            var list = new List<int>();
            for (int i = 0; i < source.Count; i++)
            {
                if (seen.Add(source[i])) list.Add(source[i]);
            }
            return list;
        }
    }
}

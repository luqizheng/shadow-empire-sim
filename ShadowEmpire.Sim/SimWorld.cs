// SimWorld.cs · ShadowEmpire.Sim · 事实流与派生视图
//
// 设计来源：docs/engine/04-truth-world-state-system.md §5 / §6 / §6.4
//
// 命名留痕（2026-XX）：
//   本类型最初命名为 `WorldContext`,但引擎**已有** `WorldContext`
//   (Conditions.cs) —— 那是条件求值的**查询契约**抽象基类(Tick / Exists /
//   IsAlive / TryGetNationValue …),`WorldStateReader` 继承它。
//   两者语义不同(查询契约 vs 事实流),故本类型改名 `SimWorld`,
//   **不覆盖**既有契约,避免破坏 ConditionEvaluator 与 WorldStateReader。
//
// 关键不变量：
//   1. append-only：_history 只增。撤回/拦截/失败 都是新事实。
//   2. 派生状态 = 投影：一切"当前世界状态"从事实流重算，不维护主状态对象。
//   3. view 缓存只在 Advance() 清；Append 不触发重算。
//   4. 朝会期间 view 冻结（SnapshotForCouncil）—— AI/玩家决策只入队，不改 view。

using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShadowEmpire.Sim
{
    /// <summary>关系值(引擎不解释语义,只当字符串标签)。</summary>
    public sealed class Relation : IEquatable<Relation>
    {
        public string Kind { get; private set; }

        public Relation(string kind)
        {
            Kind = kind ?? throw new ArgumentNullException(nameof(kind));
        }

        public static Relation Hostile => new Relation("hostile");
        public static Relation Allied => new Relation("allied");
        public static Relation Trade => new Relation("trade");
        public static Relation Neutral => new Relation("neutral");

        public bool Equals(Relation other) => other != null && Kind == other.Kind;
        public override bool Equals(object obj) => Equals(obj as Relation);
        public override int GetHashCode() => Kind.GetHashCode();
        public override string ToString() => Kind;
    }

    /// <summary>
    /// 世界视图 —— 从事实流派生的只读快照(ADR-0011 D2)。
    /// </summary>
    public sealed class WorldView
    {
        public int At { get; private set; }

        private readonly Dictionary<RelationKey, Relation> _relations;
        private readonly Dictionary<int, Dictionary<string, PayloadRef>> _agentFields;

        internal WorldView(int at,
            Dictionary<RelationKey, Relation> relations,
            Dictionary<int, Dictionary<string, PayloadRef>> agentFields)
        {
            At = at;
            _relations = relations;
            _agentFields = agentFields;
        }

        /// <summary>取主体间关系;无记录返回 null。</summary>
        public Relation Relation(int agentA, int agentB)
        {
            _relations.TryGetValue(new RelationKey(agentA, agentB), out var r);
            return r;
        }

        /// <summary>取主体私有字段;无记录返回 null。</summary>
        public PayloadRef AgentField(int agentId, string field)
        {
            if (field == null) throw new ArgumentNullException(nameof(field));
            if (!_agentFields.TryGetValue(agentId, out var fields)) return default(PayloadRef);
            fields.TryGetValue(field, out var v);
            return v;
        }

        public int RelationCount => _relations.Count;

        /// <summary>视图哈希 —— 决策缓存 / 画像缓存的 key 组成部分。</summary>
        public ulong ComputeHash()
        {
            // FNV-1a over 关系集合与主体字段(稳定排序保证同内容同哈希)
            unchecked
            {
                const ulong OFFSET = 14695981039346656037UL;
                const ulong PRIME = 1099511628211UL;
                ulong h = OFFSET;
                h = (h ^ (ulong)(uint)At) * PRIME;

                var keys = new List<RelationKey>(_relations.Keys);
                keys.Sort((a, b) => a.Value.CompareTo(b.Value));
                foreach (var k in keys)
                {
                    h = (h ^ k.Value) * PRIME;
                    var kind = _relations[k].Kind;
                    if (kind != null)
                    {
                        var bytes = System.Text.Encoding.UTF8.GetBytes(kind);
                        for (int i = 0; i < bytes.Length; i++) h = (h ^ bytes[i]) * PRIME;
                    }
                }
                return h;
            }
        }
    }

    /// <summary>
    /// 世界状态核心(ADR-0011 D5)。
    ///
    /// <para>
    /// 引擎唯一的真相来源。<see cref="Append"/> 是唯一写入口;
    /// <see cref="View"/> 是派生只读视图(带 tick 级缓存)。
    /// </para>
    /// </summary>
    public sealed class SimWorld
    {
        private readonly int _worldSeed;
        private readonly List<WorldFact> _history = new List<WorldFact>(1024);
        private readonly HashSet<ulong> _factIds = new HashSet<ulong>();
        private readonly HashSet<ulong> _cancelledMessages = new HashSet<ulong>();

        private WorldView _cachedView;
        private WorldView _frozenSnapshot;      // 朝会期间非 null
        private int _currentTick;
        private int _factSeq;

        public SimWorld(int worldSeed, int startTick = 0)
        {
            _worldSeed = worldSeed;
            _currentTick = startTick;
        }

        public int CurrentTick => _currentTick;
        public int WorldSeed => _worldSeed;
        public IReadOnlyList<WorldFact> History => _history;
        public int FactCount => _history.Count;

        /// <summary>世界史的因果链索引(按需构建)。</summary>
        public CausalChain CausalChain => new CausalChain(_history);

        // ------------------------------------------------------------------
        // 写入口
        // ------------------------------------------------------------------

        /// <summary>派生新的 FactId(同 tick 内单调递增)。</summary>
        public FactId NextFactId()
        {
            return FactId.NewId(_worldSeed, _currentTick, _factSeq++);
        }

        /// <summary>
        /// 追加事实 —— 唯一写入口。
        ///
        /// <para>校验:① 不写过去 ② Id 不重复 ③ Cause 指向上游存在。</para>
        /// </summary>
        public FactId Append(WorldFact fact)
        {
            if (fact == null) throw new ArgumentNullException(nameof(fact));

            if (fact.At < _currentTick)
                throw new SimConfigurationException(
                    $"Cannot append fact at past tick: fact.At={fact.At} < CurrentTick={_currentTick}");

            if (!_factIds.Add(fact.Id.Value))
                throw new SimConfigurationException($"Duplicate fact id: {fact.Id}");

            if (fact.Cause.Kind == CauseKind.Fact && !_factIds.Contains(fact.Cause.Ref))
                throw new CausalityViolationException(
                    $"Fact {fact.Id} references non-existent upstream fact 0x{fact.Cause.Ref:X16}");

            _history.Add(fact);

            // 取消事实要投影到"取消集合",让在途队列能过滤
            var cancel = fact as MessageCancelledFact;
            if (cancel != null) _cancelledMessages.Add(cancel.MessageId.Value);

            return fact.Id;
        }

        /// <summary>该消息是否已被取消(撤回/拦截)。</summary>
        public bool IsCancelled(MessageId id) => _cancelledMessages.Contains(id.Value);

        // ------------------------------------------------------------------
        // 读入口
        // ------------------------------------------------------------------

        /// <summary>
        /// 当前 tick 的派生视图。
        ///
        /// <para>
        /// <b>朝会冻结</b>:若 <c>_frozenSnapshot != null</c>,直接返回冻结快照 ——
        /// AI LLM 决策结果只入 ActionQueue,不改 view,玩家读到的是稳定快照。
        /// </para>
        /// </summary>
        public WorldView View
        {
            get
            {
                if (_frozenSnapshot != null) return _frozenSnapshot;
                if (_cachedView == null) _cachedView = Derive(_currentTick);
                return _cachedView;
            }
        }

        /// <summary>朝会开始 —— 拍下 view 快照并冻结。</summary>
        public WorldView SnapshotForCouncil()
        {
            _frozenSnapshot = Derive(_currentTick);
            return _frozenSnapshot;
        }

        /// <summary>朝会是否处于冻结状态。</summary>
        public bool IsCouncilFrozen => _frozenSnapshot != null;

        /// <summary>
        /// 朝会结束 —— 清快照,清 view 缓存。**不推进 tick**;
        /// 推进由 <see cref="Advance"/> 单独调用(便于 Impact 阶段先落地再推进)。
        /// </summary>
        public void EndCouncil()
        {
            _frozenSnapshot = null;
            _cachedView = null;
        }

        /// <summary>推进 tick —— 清 view 缓存(唯一失效点)。</summary>
        public void Advance()
        {
            _currentTick++;
            _cachedView = null;
            _factSeq = 0;
        }

        /// <summary>调试:强制重算 view。</summary>
        public void InvalidateView() => _cachedView = null;

        // ------------------------------------------------------------------
        // 投影
        // ------------------------------------------------------------------

        private WorldView Derive(int at)
        {
            var relations = new Dictionary<RelationKey, Relation>();
            var agentFields = new Dictionary<int, Dictionary<string, PayloadRef>>();

            for (int i = 0; i < _history.Count; i++)
            {
                var f = _history[i];
                if (f.At > at) break;   // 历史有序(At 单调不减),可提前终止

                var rel = f as RelationChangedFact;
                if (rel != null)
                {
                    relations[rel.Key] = new Relation(rel.New);
                    continue;
                }

                var self = f as AgentSelfStateChangedFact;
                if (self != null)
                {
                    if (!agentFields.TryGetValue(self.Subject, out var fields))
                    {
                        fields = new Dictionary<string, PayloadRef>();
                        agentFields[self.Subject] = fields;
                    }
                    fields[self.Field] = self.Value;
                }
            }

            return new WorldView(at, relations, agentFields);
        }

        /// <summary>人类可读的世界史摘要(最近 N 条)。</summary>
        public string Dump(int lastN = 20)
        {
            var sb = new System.Text.StringBuilder();
            int start = Math.Max(0, _history.Count - lastN);
            for (int i = start; i < _history.Count; i++)
            {
                sb.AppendLine(string.Format(CultureInfo.InvariantCulture,
                    "[t={0}] {1}  {2}", _history[i].At, _history[i].Id, _history[i].Describe()));
            }
            return sb.ToString();
        }
    }

    /// <summary>因果链断裂异常 —— 事实引用了不存在的上游。</summary>
    public sealed class CausalityViolationException : Exception
    {
        public CausalityViolationException(string message) : base(message) { }
    }
}
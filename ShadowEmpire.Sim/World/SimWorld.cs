// SimWorld.cs · ShadowEmpire.Sim · 事实流与派生视图
//
// 设计来源：docs/engine/04-truth-world-state-system.md §5 / §6 / §6.4
//
// 命名留痕（2026-XX）：
//   本类型最初命名为 `WorldContext`,但引擎**已有** `WorldContext`
//   (Conditions.cs) —— 那是条件求值的**查询契约**抽象基类(Tick / Exists /
//   IsAlive / TryGetEntityValue …),`WorldStateReader` 继承它。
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

        /// <summary>
        /// 视图哈希 —— 决策缓存 / 画像缓存的 key 组成部分。
        ///
        /// <para>
        /// <b>覆盖范围</b>：<c>At</c> + 关系集合 + <b>主体私有字段集合</b>。
        /// 三段之间有分隔标记，任一段变化都会改变哈希 —— 这是
        /// <c>TickScopedViewCache</c> / <c>DecisionCacheKey</c> /
        /// <c>DisposableTargetProfileCache</c> 赖以失效的前提。
        /// </para>
        /// </summary>
        public ulong ComputeHash()
        {
            // FNV-1a over 关系集合与主体字段(稳定排序保证同内容同哈希)
            //
            // 变更留痕：此前实现**只哈希 _relations**，_agentFields 从未被读取，
            // 而方法注释却声称覆盖"主体字段"。后果是"仅主体私有字段变化"的世界
            // 与"关系完全相同"的世界哈希相同 ⇒ 上面三个缓存都不失效
            // ⇒ 主体拿着过期视图/过期画像做决策，而 DisposableTargetProfileCache
            // 声称的"世界变了就抛错，否则主体间互相偷看"护栏静默失效。
            unchecked
            {
                ulong h = FnvOffset;
                h = (h ^ (ulong)(uint)At) * FnvPrime;

                // —— 第 1 段：关系集合（按 RelationKey.Value 升序 = 全序）——
                var keys = new List<RelationKey>(_relations.Keys);
                keys.Sort((a, b) => a.Value.CompareTo(b.Value));
                foreach (var k in keys)
                {
                    h = (h ^ k.Value) * FnvPrime;
                    h = MixString(h, _relations[k].Kind);
                }

                // —— 第 2 段：主体私有字段（subjectId 升序 + 字段名序数升序）——
                // 分隔标记：无分隔符时 "[rel][fields]" 可能与 "[rel+fields]" 拼出同一段字节。
                h = (h ^ FnvSegmentMarker) * FnvPrime;
                if (_agentFields.Count > 0)
                {
                    var subjects = new List<int>(_agentFields.Keys);
                    subjects.Sort();
                    for (int s = 0; s < subjects.Count; s++)
                    {
                        h = (h ^ (ulong)(uint)subjects[s]) * FnvPrime;

                        Dictionary<string, PayloadRef> fields = _agentFields[subjects[s]];
                        var names = new List<string>(fields.Keys);
                        names.Sort(StringComparer.Ordinal);
                        for (int i = 0; i < names.Count; i++)
                        {
                            h = MixString(h, names[i]);
                            PayloadRef v = fields[names[i]];
                            h = MixString(h, v.Schema);
                            h = (h ^ unchecked((ulong)v.ContentId)) * FnvPrime;
                            h = (h ^ (ulong)(uint)v.SizeBytes) * FnvPrime;
                        }
                    }
                }
                return h;
            }
        }

        private const ulong FnvOffset = 14695981039346656037UL;
        private const ulong FnvPrime = 1099511628211UL;

        /// <summary>段分隔标记 —— 防止不同段的字节流拼接后互相冒充。</summary>
        private const ulong FnvSegmentMarker = 0x5EUL;

        /// <summary>把一个可空字符串按 UTF-8 字节混入 FNV 累加器；null 不混入任何字节。</summary>
        private static ulong MixString(ulong h, string s)
        {
            if (s == null) return h;
            unchecked
            {
                var bytes = System.Text.Encoding.UTF8.GetBytes(s);
                for (int i = 0; i < bytes.Length; i++) h = (h ^ bytes[i]) * FnvPrime;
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
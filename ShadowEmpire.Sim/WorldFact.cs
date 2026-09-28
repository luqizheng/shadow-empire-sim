// WorldFact.cs · ShadowEmpire.Sim · append-only 事实与因果链
//
// 设计来源：docs/engine/04-truth-world-state-system.md §3 / §4
//
// 关键不变量（硬约束,不得因重构而放松）：
//   1. 事实只增不改。撤回/拦截/失败 都是**新事实**,不是旧事实的修改。
//   2. 每条事实带 CauseRef → 形成有向无环图(因果链)。
//   3. 值一律用 PayloadRef,引擎不解析载荷内容。
//   4. 不写入"过去"的事实(At < CurrentTick)—— 抛 SimConfigurationException。

using System;
using System.Collections.Generic;
using System.Globalization;

namespace ShadowEmpire.Sim
{
    /// <summary>事实 id(64 位,确定性派生)。</summary>
    public readonly struct FactId : IEquatable<FactId>
    {
        public readonly ulong Value;

        public FactId(ulong value) { Value = value; }

        public static FactId NewId(int worldSeed, int tick, int seq)
        {
            ulong high = unchecked((ulong)(uint)tick) << 32;
            ulong mid = (ulong)(ushort)(seq & 0xFFFF) << 16;
            ulong low = unchecked((ushort)(Fnv1a16(worldSeed, "fact")));
            return new FactId(high | mid | low);
        }

        private static uint Fnv1a16(int worldSeed, string streamName)
        {
            const uint FNV_OFFSET = 2166136261u;
            const uint FNV_PRIME = 16777619u;
            uint h = FNV_OFFSET;
            unchecked
            {
                h ^= (uint)worldSeed;
                h *= FNV_PRIME;
                if (streamName != null)
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(streamName);
                    for (int i = 0; i < bytes.Length; i++)
                    {
                        h ^= bytes[i];
                        h *= FNV_PRIME;
                    }
                }
            }
            return h;
        }

        public bool Equals(FactId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is FactId other && Equals(other);
        public override int GetHashCode() => Value.GetHashCode();
        public static bool operator ==(FactId a, FactId b) => a.Value == b.Value;
        public static bool operator !=(FactId a, FactId b) => a.Value != b.Value;

        public override string ToString() => "Fact#0x" + Value.ToString("X16", CultureInfo.InvariantCulture);
    }

    /// <summary>因果指针的种类。</summary>
    public enum CauseKind
    {
        /// <summary>无上游(世界初态 / 玩家直接操作)。</summary>
        None = 0,
        Fact = 1,
        Action = 2,
        Message = 3,
    }

    /// <summary>
    /// 因果指针(ADR-0011 D3)。
    ///
    /// <para>
    /// 每条事实通过 <see cref="Cause"/> 指向"触发它的上游"。
    /// 因果链 UI / 调试直接遍历它形成 DAG。
    /// </para>
    /// </summary>
    public readonly struct CauseRef : IEquatable<CauseRef>
    {
        public readonly CauseKind Kind;
        public readonly ulong Ref;      // FactId / MessageId / ActionId 的 ulong 形式

        private CauseRef(CauseKind kind, ulong value)
        {
            Kind = kind;
            Ref = value;
        }

        public static CauseRef None => new CauseRef(CauseKind.None, 0);
        public static CauseRef FromFact(FactId id) => new CauseRef(CauseKind.Fact, id.Value);
        public static CauseRef FromMessage(MessageId id) => new CauseRef(CauseKind.Message, id.Value);
        public static CauseRef FromAction(int actionId) => new CauseRef(CauseKind.Action, unchecked((ulong)(uint)actionId));

        public bool IsNone => Kind == CauseKind.None || Ref == 0;

        public bool Equals(CauseRef other) => Kind == other.Kind && Ref == other.Ref;
        public override bool Equals(object obj) => obj is CauseRef other && Equals(other);
        public override int GetHashCode() => (int)(Ref ^ (Ref >> 32)) ^ (int)Kind;
        public static bool operator ==(CauseRef a, CauseRef b) => a.Equals(b);
        public static bool operator !=(CauseRef a, CauseRef b) => !a.Equals(b);

        public override string ToString()
        {
            return IsNone ? "Cause(none)" : "Cause(" + Kind + ":0x" + Ref.ToString("X16", CultureInfo.InvariantCulture) + ")";
        }
    }

    /// <summary>
    /// 世界事实基类(ADR-0011 D1)。
    ///
    /// <para>
    /// 引擎内置 5 类事实；调用方可派生新类型。所有事实 append-only。
    /// </para>
    /// </summary>
    public abstract class WorldFact
    {
        public FactId Id { get; private set; }

        /// <summary>写入时的 tick(不写入过去)。</summary>
        public int At { get; private set; }

        /// <summary>触发本事实的上游。</summary>
        public CauseRef Cause { get; private set; }

        protected WorldFact(FactId id, int at, CauseRef cause)
        {
            Id = id;
            At = at;
            Cause = cause;
        }

        /// <summary>人类可读的简短描述(供 UI / 日志)。</summary>
        public abstract string Describe();
    }

    /// <summary>决议落定事实 —— 一个 ResolvedAction 的最终判定。</summary>
    public sealed class ActionResolvedFact : WorldFact
    {
        public int ActionId { get; private set; }
        public int From { get; private set; }
        public string Schema { get; private set; }
        public bool Succeeded { get; private set; }
        public string Reason { get; private set; }

        public ActionResolvedFact(FactId id, int at, CauseRef cause,
            int actionId, int from, string schema, bool succeeded, string reason)
            : base(id, at, cause)
        {
            ActionId = actionId;
            From = from;
            Schema = schema;
            Succeeded = succeeded;
            Reason = reason;
        }
        public override string Describe()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "行动{0}({1}) {2} by agent{3}{4}",
                ActionId, Schema, Succeeded ? "成功" : "失败", From,
                Reason != null ? " — " + Reason : "");
        }
    }

    /// <summary>状态变更事实 —— IImpactResolver.Mutations 的落地。</summary>
    public sealed class StateChangedFact : WorldFact
    {
        /// <summary>被改字段的路径,如 "agents.42.HP"。</summary>
        public string SubjectPath { get; private set; }

        public MutationOp Op { get; private set; }

        /// <summary>新值(引用,引擎不解析)。</summary>
        public PayloadRef Value { get; private set; }

        public StateChangedFact(FactId id, int at, CauseRef cause,
            string subjectPath, MutationOp op, PayloadRef value)
            : base(id, at, cause)
        {
            if (subjectPath == null) throw new ArgumentNullException(nameof(subjectPath));
            SubjectPath = subjectPath;
            Op = op;
            Value = value;
        }

        public override string Describe()
            => string.Format(CultureInfo.InvariantCulture, "{0} {1} = {2}", SubjectPath, Op, Value);
    }

    /// <summary>变更算子。</summary>
    public enum MutationOp
    {
        Set = 0,
        Add = 1,
        Remove = 2,
    }

    /// <summary>消息发出事实 —— EventRouter.Submit 的写入。</summary>
    public sealed class MessageIssuedFact : WorldFact
    {
        public MessageId MessageId { get; private set; }
        public int From { get; private set; }
        public int To { get; private set; }
        public int ArrivesAt { get; private set; }

        public MessageIssuedFact(FactId id, int at, CauseRef cause,
            MessageId messageId, int from, int to, int arrivesAt)
            : base(id, at, cause)
        {
            MessageId = messageId;
            From = from;
            To = to;
            ArrivesAt = arrivesAt;
        }

        public override string Describe()
            => string.Format(CultureInfo.InvariantCulture, "消息 {0}: {1}->{2} @{3}", MessageId, From, To, ArrivesAt);
    }

    /// <summary>消息取消事实 —— 撤回/拦截。**旧消息不被删除**,这条是新事实。</summary>
    public sealed class MessageCancelledFact : WorldFact
    {
        public MessageId MessageId { get; private set; }
        public string Reason { get; private set; }

        public MessageCancelledFact(FactId id, int at, CauseRef cause,
            MessageId messageId, string reason)
            : base(id, at, cause)
        {
            MessageId = messageId;
            Reason = reason;
        }

        public override string Describe()
            => string.Format(CultureInfo.InvariantCulture, "消息 {0} 被取消({1})", MessageId, Reason ?? "<无理由>");
    }

    /// <summary>关系变更事实 —— 势力关系/外交。</summary>
    public sealed class RelationChangedFact : WorldFact
    {
        public RelationKey Key { get; private set; }
        public string Prev { get; private set; }
        public string New { get; private set; }

        public RelationChangedFact(FactId id, int at, CauseRef cause,
            RelationKey key, string prev, string newValue)
            : base(id, at, cause)
        {
            Key = key;
            Prev = prev;
            New = newValue;
        }

        public override string Describe()
            => string.Format(CultureInfo.InvariantCulture, "关系 {0}: {1} -> {2}", Key, Prev ?? "<无>", New);
    }

    /// <summary>主体私有状态变更事实 —— 战略层 LLM 写的"自我规划"等。</summary>
    public sealed class AgentSelfStateChangedFact : WorldFact
    {
        public int Subject { get; private set; }
        public string Field { get; private set; }
        public PayloadRef Value { get; private set; }

        public AgentSelfStateChangedFact(FactId id, int at, CauseRef cause,
            int subject, string field, PayloadRef value)
            : base(id, at, cause)
        {
            Subject = subject;
            Field = field;
            Value = value;
        }

        public override string Describe()
            => string.Format(CultureInfo.InvariantCulture, "agent{0}.{1} = {2}", Subject, Field, Value);
    }

    /// <summary>
    /// 因果链遍历器(ADR-0011 D4) —— 从任一事实回溯到根因。
    /// </summary>
    public sealed class CausalChain
    {
        private readonly Dictionary<ulong, WorldFact> _byId;

        public CausalChain(IEnumerable<WorldFact> history)
        {
            _byId = new Dictionary<ulong, WorldFact>();
            if (history != null)
            {
                foreach (var f in history) _byId[f.Id.Value] = f;
            }
        }

        /// <summary>
        /// 从 <paramref name="start"/> 回溯到根因。返回链序(从最新到最旧)。
        /// 若因果断裂(指向不存在的事实),链在此终止并由 <see cref="IsComplete"/> 反映。
        /// </summary>
        public IReadOnlyList<WorldFact> TraceBack(FactId start)
        {
            var chain = new List<WorldFact>();
            var seen = new HashSet<ulong>();
            var cursor = start;

            while (cursor.Value != 0 && seen.Add(cursor.Value))
            {
                if (!_byId.TryGetValue(cursor.Value, out var f)) break;
                chain.Add(f);
                if (f.Cause.Kind != CauseKind.Fact) break;
                cursor = new FactId(f.Cause.Ref);
            }

            return chain;
        }

        /// <summary>从 <paramref name="start"/> 出发,能否追到无上游的根因。</summary>
        public bool IsComplete(FactId start)
        {
            foreach (var f in TraceBack(start))
            {
                if (f.Cause.Kind == CauseKind.Fact && !_byId.ContainsKey(f.Cause.Ref))
                    return false;
            }
            return true;
        }
    }
}
// MessageEnvelope.cs · ShadowEmpire.Sim · 消息信封
//
// 设计来源：docs/engine/02-event-message-system.md §2 / §5 / §6
//
// 关键不变量：
//   1. Id 全局唯一 —— 由 (worldSeed, tick, seq) 确定性派生,不依赖 Dictionary 顺序
//   2. IssuedAt <= ArrivesAt —— 任何消息至少延迟 0 tick
//   3. Cancelled == true ⇒ 永不投递,但世界史上有"它被取消"这条事实
//   4. Payload 是 PayloadRef(引用),不是裸对象 —— 引擎不解析载荷
//
// 编译约束：C# 9 / Nullable=disable / TreatWarningsAsErrors=true
// 因此不用 init-only record struct(C# 10+),改用 readonly struct + 构造赋值。

using System;
using System.Globalization;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 载荷引用（ADR-0009 D1）。
    ///
    /// <para>
    /// 引擎不解析载荷内容 —— 只持有 (Schema, ContentId, SizeBytes)。
    /// 由调用方负责 ContentId → JSON 字节 的查表。
    /// </para>
    /// </summary>
    public readonly struct PayloadRef : IEquatable<PayloadRef>
    {
        /// <summary>载荷模式,如 "rumor.v3" / "decree.v2" / "attack.v1"。</summary>
        public readonly string Schema;

        /// <summary>调用方序列化层中的内容索引。</summary>
        public readonly long ContentId;

        /// <summary>字节大小(用于预算检查);引擎不据此解析内容。</summary>
        public readonly int SizeBytes;

        public PayloadRef(string schema, long contentId, int sizeBytes)
        {
            Schema = schema;
            ContentId = contentId;
            SizeBytes = sizeBytes;
        }

        /// <summary>空载荷 —— 用于"只关心事件类型,不关心内容"的场合。</summary>
        public static PayloadRef Empty(string schema)
        {
            return new PayloadRef(schema, 0, 0);
        }

        public bool Equals(PayloadRef other)
        {
            return ContentId == other.ContentId
                && SizeBytes == other.SizeBytes
                && string.Equals(Schema, other.Schema, StringComparison.Ordinal);
        }

        public override bool Equals(object obj) => obj is PayloadRef other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int h = Schema != null ? Schema.GetHashCode() : 0;
                h = (h * 397) ^ ContentId.GetHashCode();
                h = (h * 397) ^ SizeBytes;
                return h;
            }
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "PayloadRef({0}#{1}, {2}B)", Schema ?? "<null>", ContentId, SizeBytes);
        }
    }

    /// <summary>消息 id(64 位,确定性派生)。</summary>
    // PERF-ROUTING-03-R1:实现 IComparable —— InFlightQueue 主索引的复合键
    // (recipient, arrivesAt, MessageId) 需按整条 id 排序(Rust 侧 MessageId
    // 已派生 Ord,两侧对齐)。
    public readonly struct MessageId : IEquatable<MessageId>, IComparable<MessageId>
    {
        public readonly ulong Value;

        public MessageId(ulong value) { Value = value; }

        /// <summary>
        /// 确定性派生:高 32 位 = tick,中 16 位 = seq,低 16 位 = worldSeed 派生前缀。
        /// 保证同 (seed, tick, seq) 必得同一 id —— 回放确定性(ADR-0001 D7)。
        /// </summary>
        public static MessageId NewId(int worldSeed, int tick, int seq)
        {
            if (seq < 0 || seq > ushort.MaxValue)
                throw new SimConfigurationException(
                    $"Message seq {seq} out of range [0, {ushort.MaxValue}]");

            ulong high = unchecked((ulong)(uint)tick) << 32;
            ulong mid = (ulong)(ushort)seq << 16;
            ulong low = unchecked((ushort)(Fnv1a16(worldSeed, "msg")));
            return new MessageId(high | mid | low);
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

        public bool Equals(MessageId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is MessageId other && Equals(other);
        public override int GetHashCode() => Value.GetHashCode();
        public int CompareTo(MessageId other) => Value.CompareTo(other.Value);
        public static bool operator ==(MessageId a, MessageId b) => a.Value == b.Value;
        public static bool operator !=(MessageId a, MessageId b) => a.Value != b.Value;

        public override string ToString()
        {
            return "Msg#0x" + Value.ToString("X16", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>可信度三档(与既有 Message 契约的 fidelity 同构)。</summary>
    public enum TrustLevel
    {
        /// <summary>不可信 —— 传闻级别。</summary>
        Low = 0,

        /// <summary>部分可信 —— 转述级别。</summary>
        Medium = 1,

        /// <summary>可信 —— 直递/亲见级别。</summary>
        High = 2,
    }

    /// <summary>
    /// 消息信封（ADR-0009 D2）。
    ///
    /// <para>
    /// <b>不可变</b>:构造后字段只读。撤回/拦截不修改本对象,而是通过
    /// <c>InFlightQueue.TryCancel</c> 在 <b>世界史</b> 上追加一条
    /// <c>MessageCancelledFact</c>(见 WorldFact.cs)。
    /// </para>
    /// </summary>
    public sealed class MessageEnvelope
    {
        public MessageId Id { get; private set; }

        /// <summary>发件主体。内部触发时可为 0。</summary>
        public int From { get; private set; }

        /// <summary>收件主体。路由前可空(由 IMessageRouting 填)。</summary>
        public int To { get; internal set; }

        /// <summary>消息种类,如 "decree" / "rumor" / "attack" / "envoy"。</summary>
        public string Kind { get; private set; }

        public PayloadRef Payload { get; private set; }

        /// <summary>发出 tick。</summary>
        public int IssuedAt { get; private set; }

        /// <summary>预计到达 tick(路由阶段计算)。</summary>
        public int ArrivesAt { get; internal set; }

        public TrustLevel Trust { get; internal set; }

        /// <summary>世界史里的因果指针 —— 哪条事实导致它被发出去。</summary>
        public CauseRef Cause { get; private set; }

        /// <summary>
        /// 构造消息信封。
        ///
        /// <para>
        /// 公开是为了让调用方能在装配期构造试探性信封（如路由裁决前）;
        /// 正常路径请走 <see cref="EventRouter.Send"/>。
        /// </para>
        /// </summary>
        public MessageEnvelope(
            MessageId id, int from, string kind, PayloadRef payload,
            int issuedAt, int arrivesAt, TrustLevel trust, CauseRef cause)
        {
            if (id.Value == 0)
                throw new SimConfigurationException("MessageEnvelope.Id must be non-zero");
            if (kind == null)
                throw new ArgumentNullException(nameof(kind));
            if (arrivesAt < issuedAt)
                throw new SimConfigurationException(
                    $"MessageEnvelope.ArrivesAt({arrivesAt}) < IssuedAt({issuedAt})");

            Id = id;
            From = from;
            Kind = kind;
            Payload = payload;
            IssuedAt = issuedAt;
            ArrivesAt = arrivesAt;
            Trust = trust;
            Cause = cause;
            To = 0;
        }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "{0} {1}->{2} kind={3} arrive@{4} trust={5}",
                Id, From, To, Kind, ArrivesAt, Trust);
        }
    }
}
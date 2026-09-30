// InFlightQueue.cs · ShadowEmpire.Sim · 在途队列
//
// 设计来源：docs/engine/02-event-message-system.md §3 / §4
//
// 命名留痕（2026-XX）：
//   本文件初版定义了 `IMessageRouting`(收件人裁决),但引擎**已有**
//   `IMessageRouting`(MessageDelivery.cs) —— 那是**渠道选择**契约
//   (`ChannelFor(OccurredEvent, string, ListenerTier)`)。两者语义不同
//   (选路 vs 选收件人),故本文件的契约改名 `IRoutePlanner`,
//   **不覆盖**既有契约,避免破坏 MessageBus。
//
// 关键不变量：
//   1. 路由判定权在调用方（IRoutePlanner 必须注入，引擎不提供默认实现）。
//   2. 重复入队同一 MessageId → 抛 SimConfigurationException（不静默）。
//   3. 取消不删除消息 —— 写一条 MessageCancelledFact 作为新事实。
//   4. Pull 不删除元素；在途仍是世界史的**投影**，不是独立队列。
//   5. **投递至多一次**：台账键 = (MessageId, RecipientId)，与管道 A 的
//      WorldHistory._deliveredKeys（eventId:listenerId）同构。
//      记账由 EventRouter.Deliver 完成 —— 先记账再交付。
//   6. 稳定排序：(recipientId asc, arrivesAt asc, messageId asc)，不依赖 Dictionary 顺序。

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>路由裁决的一个收件人。</summary>
    public readonly struct RoutedRecipient
    {
        public readonly int To;
        public readonly int ArrivesAt;
        public readonly TrustLevel Trust;

        public RoutedRecipient(int to, int arrivesAt, TrustLevel trust)
        {
            To = to;
            ArrivesAt = arrivesAt;
            Trust = trust;
        }
    }

    /// <summary>
    /// 收件人裁决接缝(ADR-0009 D4)。
    ///
    /// <para>
    /// <b>必须注入</b>：同一条"皇帝驾崩"在慢节奏游戏里可能要 5 tick 才到属地,
    /// 在实时同步的游戏里可能即时到达 —— 引擎不替游戏决定。
    /// </para>
    ///
    /// <para>
    /// <b>与既有 <see cref="IMessageRouting"/> 的区别</b>：既有契约选**渠道**
    /// (<c>ChannelFor</c>),本契约选**收件人与到达时间**。两者正交。
    /// </para>
    /// </summary>
    public interface IRoutePlanner
    {
        /// <summary>给定一条待发消息,返回收件人列表(引擎会为每个收件人建副本)。</summary>
        IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope envelope, WorldView view);

        /// <summary>
        /// 给定主体 + 当前 tick,返回本 tick 应投递的消息。
        /// 默认实现由 InFlightQueue 提供；调用方可覆盖(如"附庸只收到宗主转发的")。
        /// </summary>
        IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view);
    }

    /// <summary>
    /// 在途队列(ADR-0009 D5)—— 世界史的**投影**,不是独立队列。
    ///
    /// <para>
    /// <b>它是什么</b>：一个 (recipientId, arrivesAt) → envelope 的索引。
    /// <b>它不是什么</b>：不是消息的唯一存储 —— 消息本体在 <see cref="SimWorld"/> 的
    /// MessageIssuedFact 里。这里只是加速"某主体在 tick T 收到什么"的查询。
    /// </para>
    /// </summary>
    public sealed class InFlightQueue : IRoutePlanner
    {
        // 主索引：按 (recipientId, arrivesAt, messageId) 复合键排序 —— 稳定、可预测
        private readonly SortedDictionary<ulong, List<MessageEnvelope>> _byRecipient;
        private readonly Dictionary<ulong, MessageEnvelope> _byCopies;    // (msgId,to) → envelope
        private readonly Dictionary<ulong, List<MessageEnvelope>> _byMessage; // msgId → 全部副本

        // 投递台账 —— 键 = (msgId, recipient)，与 _byCopies 同键域。
        // 与管道 A 的 WorldHistory._deliveredKeys（eventId:listenerId）同构，
        // 但同样**只在内存**：投递是过程不是事实，不进 append-only 世界史。
        private readonly HashSet<ulong> _deliveredCopies;

        private readonly SimWorld _world;

        public InFlightQueue(SimWorld world)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _byRecipient = new SortedDictionary<ulong, List<MessageEnvelope>>();
            // 变更留痕 (2026-XX): 原按 MessageId 去重 → 一条消息投给 N 个收件人时
            // 第 2 个就被判重复。正确语义是 **(MessageId, RecipientId) 唯一** ——
            // 一条消息对每个收件人各有一份副本。
            _byCopies = new Dictionary<ulong, MessageEnvelope>();
            _byMessage = new Dictionary<ulong, List<MessageEnvelope>>();
            _deliveredCopies = new HashSet<ulong>();
        }

        /// <summary>已投递的副本数（一条消息投给 N 人 = 最多 N 条）。</summary>
        public int DeliveredCopyCount => _deliveredCopies.Count;

        /// <summary>这份副本是否已投递给该收件人（审计 / 复现用）。</summary>
        public bool IsCopyDelivered(MessageId id, int recipient)
        {
            return _deliveredCopies.Contains(MakeCopyKey(id, recipient));
        }

        /// <summary>投递台账的快照（供复现 / 对账）。</summary>
        public HashSet<ulong> GetDeliveredCopyKeys() => new HashSet<ulong>(_deliveredCopies);

        /// <summary>
        /// 追记一条投递 —— 幂等，重复记账不报错（同一副本可能被两个调用方各拉一次）。
        ///
        /// <para>
        /// 键必须是 **(MessageId, RecipientId)**：<c>EventRouter.Send</c> 给每个收件人
        /// 建一份独立信封，但它们**共用同一个 MessageId**。只按 MessageId 记账的话，
        /// 一条消息只有 id 最小的收件人拿得到，其余收件人永远收不到。
        /// </para>
        /// </summary>
        public void RecordDelivered(MessageEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));
            _deliveredCopies.Add(MakeCopyKey(envelope.Id, envelope.To));
        }

        /// <summary>在途副本总数(一条消息投给 N 人 = N 份)。</summary>
        public int Count => _byCopies.Count;

        /// <summary>去重后的消息条数(一条消息投给 N 人 = 1 条)。</summary>
        public int DistinctMessageCount => _byMessage.Count;

        /// <summary>
        /// 唯一入队入口。
        /// </summary>
        /// <exception cref="SimConfigurationException">同一消息投给同一收件人两次</exception>
        public void Append(MessageEnvelope envelope)
        {
            if (envelope == null) throw new ArgumentNullException(nameof(envelope));

            // 去重键 = (MessageId, RecipientId) 的组合
            ulong copyKey = MakeCopyKey(envelope.Id, envelope.To);
            if (_byCopies.ContainsKey(copyKey))
                throw new SimConfigurationException(
                    $"Duplicate message copy in InFlightQueue: {envelope.Id} -> agent {envelope.To}");

            // 已取消的消息仍入队（世界史上它"发出过"），但 Pull 时会被过滤
            _byCopies[copyKey] = envelope;

            if (!_byMessage.TryGetValue(envelope.Id.Value, out var copies))
            {
                copies = new List<MessageEnvelope>(1);
                _byMessage[envelope.Id.Value] = copies;
            }
            copies.Add(envelope);

            var key = MakeKey(envelope.To, envelope.ArrivesAt, envelope.Id);
            if (!_byRecipient.TryGetValue(key, out var list))
            {
                list = new List<MessageEnvelope>(1);
                _byRecipient[key] = list;
            }
            list.Add(envelope);
        }

        /// <summary>
        /// 拉取某主体在 tick <paramref name="at"/> **尚未投递**的消息(稳定排序)。
        ///
        /// <para>
        /// 三重过滤：收件人匹配 → 已到期(ArrivesAt ≤ at) → 既未取消也未投过。
        /// </para>
        /// <para>
        /// 不删除元素 —— 取消由 <see cref="SimWorld.IsCancelled"/> 过滤，
        /// 「已投过」由投递台账过滤。台账是<b>调用方在取走之后</b>记账的
        /// （见 <see cref="RecordDelivered"/> / <c>EventRouter.Deliver</c>），
        /// 所以本方法仍是纯投影，可被审计代码安全地反复查询。
        /// </para>
        /// </summary>
        public IReadOnlyList<MessageEnvelope> Pull(int recipient, int at)
        {
            var result = new List<MessageEnvelope>();

            // key 布局 = recipient(32) | arrivesAt(16) | messageIdLow16(16)
            // 变更留痕 (2026-XX): 原实现用 lo/hi 双界 + break,但 key 的高位是
            // recipient —— 一旦某个 recipient 的 key 超过 hi,break 会终止
            // **整个字典**的扫描,后面其他 recipient 的消息全部丢失。
            // 正确做法: 逐条比较 recipient 段,只过滤出目标 recipient,
            //           再在其内部按 arrivesAt 过滤。数据量小(每 tick 数千条),
            //           线性扫描可接受,且语义绝对正确。
            int target = recipient;

            foreach (var kvp in _byRecipient)
            {
                ulong key = kvp.Key;
                int keyRecipient = (int)(key >> 32);
                if (keyRecipient != target) continue;      // 不是这个收件人

                int keyArrives = (int)((key >> 16) & 0xFFFF);
                if (keyArrives > at) continue;             // 还没到

                var list = kvp.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    var env = list[i];
                    if (_world.IsCancelled(env.Id)) continue;   // 撤回/拦截 → 不投递
                    if (_deliveredCopies.Contains(MakeCopyKey(env.Id, env.To))) continue;   // 已投过 → 不重投
                    result.Add(env);
                }
            }

            return result;
        }

        /// <summary>按 id 查消息(含已取消的)—— 审计/因果链用,返回第一份副本。</summary>
        public bool TryGet(MessageId id, out MessageEnvelope envelope)
        {
            if (_byMessage.TryGetValue(id.Value, out var copies) && copies.Count > 0)
            {
                envelope = copies[0];
                return true;
            }
            envelope = null;
            return false;
        }

        /// <summary>取某条消息的全部收件副本(稳定排序: to asc)。</summary>
        public IReadOnlyList<MessageEnvelope> CopiesOf(MessageId id)
        {
            if (!_byMessage.TryGetValue(id.Value, out var copies))
                return Array.Empty<MessageEnvelope>();

            var sorted = new List<MessageEnvelope>(copies);
            sorted.Sort((a, b) => a.To.CompareTo(b.To));
            return sorted;
        }

        // ---- IRoutePlanner 实现 ----

        /// <summary>
        /// 队列自身不做收件人裁决 —— 那是调用方的判定权。
        /// 此处直接抛错,提醒调用方注入真正的 planner。
        /// </summary>
        public IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope envelope, WorldView view)
        {
            throw new SimConfigurationException(
                "InFlightQueue does not decide recipients. Inject a real IRoutePlanner " +
                "(engine has no default routing policy — see ADR-0009 D4).");
        }

        /// <summary>默认拉取实现 —— 调用方可覆盖(如"附庸只收到宗主转发的")。</summary>
        public IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view)
        {
            return Pull(recipient, at);
        }

        // key = recipient(32) | arrivesAt(16) | messageIdLow16(16) —— 便于区间扫描
        private static ulong MakeKey(int recipient, int arrivesAt, MessageId id)
        {
            return MakeKeyPrefix(recipient, arrivesAt) | (id.Value & 0xFFFFUL);
        }

        // 去重键 = messageId(48) | recipient(16) —— 一条消息对每个收件人各一份
        private static ulong MakeCopyKey(MessageId id, int recipient)
        {
            return (id.Value & 0xFFFFFFFFFFFFUL) | ((ulong)(ushort)recipient << 48);
        }

        private static ulong MakeKeyPrefix(int recipient, int arrivesAt)
        {
            unchecked
            {
                // 变更留痕 (2026-XX): 原式漏了 <<16,arrivesAt 落在第 0-15 位,
                // 与 messageId 低 16 位段**重叠** → 两者互相污染,
                // Pull 的 arrivesAt 过滤完全失效。
                return ((ulong)(uint)recipient << 32) | ((ulong)(ushort)arrivesAt << 16);
            }
        }
    }
}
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
//   2. 重复入队同一 (MessageId, RecipientId) → 抛 SimConfigurationException（不静默）。
//   3. 取消不删除消息 —— 写一条 MessageCancelledFact 作为新事实。
//   4. Pull 不删除元素；在途仍是世界史的**投影**，不是独立队列。
//   5. **投递至多一次**：台账键 = (MessageId, RecipientId)，与管道 A 的
//      WorldHistory._deliveredKeys（eventId:listenerId）同构。
//      记账由 EventRouter.Deliver 完成 —— 先记账再交付。
//   6. 稳定排序：(recipientId asc, arrivesAt asc, messageId asc)，不依赖 Dictionary 顺序。
//
// PERF-ROUTING-03-R1：主索引与副本键弃用手工位打包（ulong），改为复合键
// (recipient, arrivesAt, MessageId) / (MessageId, RecipientId)。旧打包有三类
// 位宽缺陷：
//   * 副本键 recipient 截到 u16 —— -1 与 65535、1 与 65537 互相碰撞，副本
//     唯一性与投递台账在越界 recipient 下失效；
//   * 主键 arrivesAt 截到 u16 —— 存储位宽不足，≥65536 回绕（65536→0），
//     Pull 的到期过滤跨 65536 tick 失效（未到先达）；
//   * MessageId 只保留低位 —— 副本键截低 48 位、主键仅低 16 位：高位不同的
//     两条 id 可能互相碰撞（同 seed、同 seq、同 recipient、tick 相差 65536 的
//     NewId 低 48 位全同，第二条副本被误判"重复入队"直接丢失）；主键还因
//     messageId 位段过窄令同桶排序退化为插入序，违反不变量 6（messageId asc）。
// 复合键下 Pull 走 SortedSet.GetViewBetween 有界区间查询，只访问
// (recipient, arrivesAt ≤ at) 的记录，消除旧实现的全字典扫描（与 Rust
// BTreeMap::range 同构）。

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
        // 主索引:键 = (recipientId, arrivesAt, messageId) 复合元组 —— 稳定、可预测。
        // 键天然唯一:同 (MessageId, RecipientId) 的副本在 Append 已被拒(键的
        // 第 1、3 分量与之等价)。
        // PERF-ROUTING-03-R1:_byRecipientOrder 提供有序视图(GetViewBetween 区间
        // 查询),_byRecipient 提供键→信封的 O(1) 取回;append-only,两侧同步加。
        private readonly SortedSet<(int Recipient, int ArrivesAt, MessageId Id)> _byRecipientOrder;
        private readonly Dictionary<(int Recipient, int ArrivesAt, MessageId Id), MessageEnvelope> _byRecipient;

        // (msgId,to) → envelope。变更留痕 (2026-XX): 原按 MessageId 去重 → 一条
        // 消息投给 N 个收件人时第 2 个就被判重复。正确语义是 **(MessageId,
        // RecipientId) 唯一** —— 一条消息对每个收件人各有一份副本。
        // PERF-ROUTING-03-R1:键改为 (MessageId, int) 元组,不再手工位打包。
        private readonly Dictionary<(MessageId Id, int Recipient), MessageEnvelope> _byCopies;
        private readonly Dictionary<ulong, List<MessageEnvelope>> _byMessage; // msgId → 全部副本

        // 投递台账 —— 键 = (msgId, recipient)，与 _byCopies 同键域。
        // 与管道 A 的 WorldHistory._deliveredKeys（eventId:listenerId）同构，
        // 但同样**只在内存**：投递是过程不是事实，不进 append-only 世界史。
        private readonly HashSet<(MessageId Id, int Recipient)> _deliveredCopies;

        private readonly SimWorld _world;

        public InFlightQueue(SimWorld world)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _byRecipientOrder = new SortedSet<(int, int, MessageId)>();
            _byRecipient = new Dictionary<(int, int, MessageId), MessageEnvelope>();
            _byCopies = new Dictionary<(MessageId, int), MessageEnvelope>();
            _byMessage = new Dictionary<ulong, List<MessageEnvelope>>();
            _deliveredCopies = new HashSet<(MessageId, int)>();
        }

        /// <summary>已投递的副本数（一条消息投给 N 人 = 最多 N 条）。</summary>
        public int DeliveredCopyCount => _deliveredCopies.Count;

        /// <summary>这份副本是否已投递给该收件人（审计 / 复现用）。</summary>
        public bool IsCopyDelivered(MessageId id, int recipient)
        {
            return _deliveredCopies.Contains((id, recipient));
        }

        /// <summary>投递台账的快照（供复现 / 对账）。</summary>
        public HashSet<(MessageId Id, int Recipient)> GetDeliveredCopyKeys()
            => new HashSet<(MessageId, int)>(_deliveredCopies);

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
            _deliveredCopies.Add((envelope.Id, envelope.To));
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

            // 去重键 = (MessageId, RecipientId) —— 元组键,无位打包、无截断碰撞。
            // 已取消的消息仍入队（世界史上它"发出过"），但 Pull 时会被过滤。
            // PERF-ROUTING-03-R1 R3:TryAdd 一次哈希查找同时完成"查重 + 插入"
            // (与 Rust 侧 entry API 同构)。
            var copyKey = (envelope.Id, envelope.To);
            if (!_byCopies.TryAdd(copyKey, envelope))
                throw new SimConfigurationException(
                    $"Duplicate message copy in InFlightQueue: {envelope.Id} -> agent {envelope.To}");

            if (!_byMessage.TryGetValue(envelope.Id.Value, out var copies))
            {
                copies = new List<MessageEnvelope>(1);
                _byMessage[envelope.Id.Value] = copies;
            }
            copies.Add(envelope);

            // 主索引:键 (To, ArrivesAt, Id) 与去重键等价唯一 → Add 必为新条目
            var key = (envelope.To, envelope.ArrivesAt, envelope.Id);
            _byRecipient[key] = envelope;
            var added = _byRecipientOrder.Add(key);
            System.Diagnostics.Debug.Assert(added, "byRecipient key must be unique");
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

            // PERF-ROUTING-03-R1:复合键 (recipient, arrivesAt, messageId) 下
            // recipient 居首,GetViewBetween 有界区间查询天然安全 —— 只访问
            // 指定 recipient 且 arrivesAt ≤ at 的记录,O(log N + 命中数)。
            // (旧实现先因 break 扫描丢消息、后为修正确性退成 O(N) 全字典扫描;
            //  更早的位打包还有 arrivesAt 截 u16 回绕的 bug,均一并消除。)
            // 下界 = (recipient, int.MinValue, id=0),上界 = (recipient, at,
            // id=ulong.MaxValue) —— at ≥ int.MinValue 恒成立,区间恒合法。
            var lower = (recipient, int.MinValue, new MessageId(0UL));
            var upper = (recipient, at, new MessageId(ulong.MaxValue));

            foreach (var key in _byRecipientOrder.GetViewBetween(lower, upper))
            {
                var env = _byRecipient[key];
                if (_world.IsCancelled(env.Id)) continue;   // 撤回/拦截 → 不投递
                if (_deliveredCopies.Contains((env.Id, env.To))) continue;   // 已投过 → 不重投
                result.Add(env);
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
    }
}
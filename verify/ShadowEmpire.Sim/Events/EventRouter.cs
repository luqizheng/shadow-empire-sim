// EventRouter.cs · ShadowEmpire.Sim · 事件路由与取消传播
//
// 设计来源：docs/engine/02-event-message-system.md §3 / §7
//
// 关键不变量：
//   1. Send → 写 MessageIssuedFact 到世界史 + 入 InFlightQueue（唯一入口）。
//   2. Cancel → 写 MessageCancelledFact 到世界史，**不删**原消息。
//   3. 取消不存在的消息 → 抛 SimConfigurationException（不静默）。
//   4. 路由判定走注入的 IMessageRouting，引擎不写任何游戏规则。

using System;
using System.Collections.Generic;

namespace ShadowEmpire.Sim
{
    /// <summary>
    /// 事件路由器(ADR-0009 D6)。
    ///
    /// <para>
    /// 发消息 = ① 问调用方路由 ② 写世界史 ③ 入在途队列。
    /// 取消 = ① 写取消事实 ②（原消息留在世界史，Pull 时被过滤）。
    /// </para>
    /// </summary>
    public sealed class EventRouter
    {
        private readonly SimWorld _world;
        private readonly InFlightQueue _inFlight;
        private readonly IRoutePlanner _planner;
        private readonly int _worldSeed;
        private int _msgSeq;

        public EventRouter(SimWorld world, InFlightQueue inFlight,
                           IRoutePlanner planner, int worldSeed)
        {
            _world = world ?? throw new ArgumentNullException(nameof(world));
            _inFlight = inFlight ?? throw new ArgumentNullException(nameof(inFlight));
            _planner = planner ?? throw new ArgumentNullException(nameof(planner));
            _worldSeed = worldSeed;
        }

        public InFlightQueue InFlight => _inFlight;

        /// <summary>本 tick 已发消息数（用于 seq 派生的诊断）。</summary>
        public int SentThisTick => _msgSeq;

        /// <summary>tick 切换时重置 seq（id 派生需要）。</summary>
        public void BeginTick(int tick)
        {
            if (tick != _world.CurrentTick)
                throw new SimConfigurationException(
                    $"EventRouter.BeginTick({tick}) != world.CurrentTick({_world.CurrentTick})");
            _msgSeq = 0;
        }

        /// <summary>
        /// 发一条消息 —— 问调用方路由后,给每个收件人建一份副本。
        ///
        /// <param name="from">发件主体(内部触发可为 0)。</param>
        /// <param name="kind">消息种类,调用方路由与 Perception 都按它分流。</param>
        /// <param name="payload">载荷引用(引擎不解析)。</param>
        /// <param name="trust">发件人指定的初始可信度;路由可覆盖。</param>
        /// <param name="cause">因果指针 —— 哪条事实导致它发出去。</param>
        public IReadOnlyList<MessageEnvelope> Send(
            int from, string kind, PayloadRef payload,
            TrustLevel trust, CauseRef cause)
        {
            if (kind == null) throw new ArgumentNullException(nameof(kind));

            var view = _world.View;
            var issuedAt = _world.CurrentTick;
            var id = MessageId.NewId(_worldSeed, issuedAt, _msgSeq);

            // 先用一个"未定收件人"的信封问路由
            var probe = new MessageEnvelope(id, from, kind, payload,
                issuedAt, issuedAt, trust, cause);

            var recipients = _planner.Decide(probe, view);
            if (recipients == null || recipients.Count == 0)
            {
                // 不静默：没有收件人是配置问题
                throw new SimConfigurationException(
                    $"IRoutePlanner returned no recipients for kind='{kind}' from agent {from}");
            }

            var issued = new List<MessageEnvelope>(recipients.Count);

            // 稳定排序：按 (to asc, arrivesAt asc) —— 不依赖调用方返回顺序
            var sorted = new List<RoutedRecipient>(recipients);
            sorted.Sort((a, b) =>
            {
                int c = a.To.CompareTo(b.To);
                if (c != 0) return c;
                c = a.ArrivesAt.CompareTo(b.ArrivesAt);
                if (c != 0) return c;
                return a.Trust.CompareTo(b.Trust);
            });

            // 重复收件人检查（同一 tick 同一消息不应投给同一人两次）
            int prevTo = int.MinValue;
            foreach (var r in sorted)
            {
                if (r.To == prevTo)
                    throw new SimConfigurationException(
                        $"IRoutePlanner returned duplicate recipient agent {r.To}");
                prevTo = r.To;

                if (r.ArrivesAt < issuedAt)
                    throw new SimConfigurationException(
                        $"IRoutePlanner returned ArrivesAt({r.ArrivesAt}) < IssuedAt({issuedAt})");

                // 每个收件人一份独立信封(同 MessageId —— 副本语义由 InFlightQueue 承载)
                var env = new MessageEnvelope(id, from, kind, payload,
                    issuedAt, r.ArrivesAt, r.Trust, cause)
                {
                    To = r.To,
                };

                // ① 写世界史
                var factId = _world.NextFactId();
                _world.Append(new MessageIssuedFact(factId, issuedAt, cause,
                    id, from, r.To, r.ArrivesAt));

                // ② 入在途队列
                _inFlight.Append(env);
                issued.Add(env);
            }

            _msgSeq++;
            return issued;
        }

        /// <summary>
        /// 取消一条在途消息(撤回/拦截)。
        ///
        /// <para>
        /// <b>不删除原消息</b> —— 写一条 MessageCancelledFact 作为新事实;
        /// 原消息仍可按 id 查到(审计),但 Pull 时不再投递。
        /// </para>
        /// </summary>
        public void Cancel(MessageId id, string reason, CauseRef cause)
        {
            if (!_inFlight.TryGet(id, out var env))
                throw new SimConfigurationException(
                    $"Cannot cancel unknown message: {id}");

            if (_world.IsCancelled(id))
                throw new SimConfigurationException(
                    $"Message already cancelled: {id}");

            var factId = _world.NextFactId();
            _world.Append(new MessageCancelledFact(factId, _world.CurrentTick, cause, id, reason));
        }

        /// <summary>
        /// 拉取某主体本 tick 应投递的消息(稳定排序)。
        ///
        /// <para>
        /// <b>先记账再交付</b>（与 <c>MessageBus.DeliverDue</c> 同构）：
        /// 取出后立刻把每份副本写进投递台账，再交给调用方。
        /// </para>
        /// <para>
        /// 顺序反了会出事 —— 若先交付、回调中途抛错，重跑时同一 tick 会把同一份副本
        /// 再交一次，主体就重复感知了。「至多一次」是可复现性的前提，不是优化。
        /// </para>
        /// </summary>
        public IReadOnlyList<MessageEnvelope> Deliver(int recipient, int at)
        {
            var due = _inFlight.Pull(recipient, at);

            for (int i = 0; i < due.Count; i++)
            {
                _inFlight.RecordDelivered(due[i]);
            }

            return due;
        }
    }
}
// TestEventMessageSystem.cs · ShadowEmpire.Sim.Tests · 事件/消息系统测试
//
// 覆盖 docs/engine/02-event-message-system.md 的全部不变量：
//   * 重复入队报错
//   * Pull 在 tick 边界只返回 ArrivesAt <= at
//   * 取消后仍可按 id 查到，但 Pull 不返回
//   * 稳定排序
//   * 路由判定权在调用方（InFlightQueue.Decide 抛错）
//   * 取消不存在的消息报错

using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>测试桩路由：把消息投给固定名单。</summary>
    internal sealed class StubRoutePlanner : IRoutePlanner
    {
        private readonly List<RoutedRecipient> _recipients;
        public int DecideCallCount { get; private set; }

        public StubRoutePlanner(params RoutedRecipient[] recipients)
        {
            _recipients = new List<RoutedRecipient>(recipients);
        }

        public IReadOnlyList<RoutedRecipient> Decide(MessageEnvelope envelope, WorldView view)
        {
            DecideCallCount++;
            return _recipients;
        }

        public IReadOnlyList<MessageEnvelope> PullFor(int recipient, int at, WorldView view)
        {
            return Array.Empty<MessageEnvelope>();
        }
    }

    public class TestEventMessageSystem
    {
        private static (SimWorld, InFlightQueue, EventRouter) MakeRig(
            IRoutePlanner planner, int seed = 42)
        {
            var world = new SimWorld(seed);
            var queue = new InFlightQueue(world);
            var router = new EventRouter(world, queue, planner, seed);
            router.BeginTick(0);
            return (world, queue, router);
        }

        [Fact]
        public void Send_WritesFactAndEnqueues()
        {
            var planner = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (world, queue, router) = MakeRig(planner);

            var sent = router.Send(1, "decree", PayloadRef.Empty("decree.v1"),
                TrustLevel.High, CauseRef.None);

            Assert.Single(sent);
            Assert.Equal(1, world.FactCount);              // 一条 MessageIssuedFact
            Assert.Equal(1, queue.Count);
            Assert.Equal(7, sent[0].To);
        }

        [Fact]
        public void DuplicateCopyToSameRecipient_Throws()
        {
            var planner = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (world, queue, router) = MakeRig(planner);

            var env = new MessageEnvelope(MessageId.NewId(42, 0, 0), 1, "x",
                PayloadRef.Empty("x"), 0, 0, TrustLevel.Low, CauseRef.None);
            queue.Append(env);

            // 同一消息投给同一收件人两次 → 重复副本
            Assert.Throws<SimConfigurationException>(() => queue.Append(env));
        }

        [Fact]
        public void OneMessage_MultipleRecipients_AreDistinctCopies()
        {
            var planner = new StubRoutePlanner(
                new RoutedRecipient(7, 0, TrustLevel.High),
                new RoutedRecipient(8, 0, TrustLevel.Low),
                new RoutedRecipient(9, 2, TrustLevel.Medium));
            var (world, queue, router) = MakeRig(planner);

            var sent = router.Send(1, "decree", PayloadRef.Empty("d"),
                TrustLevel.High, CauseRef.None);

            Assert.Equal(3, sent.Count);
            Assert.Equal(3, queue.Count);                    // 3 份副本
            Assert.Equal(1, queue.DistinctMessageCount);     // 但只有 1 条消息
            Assert.Equal(3, queue.CopiesOf(sent[0].Id).Count);

            // 三份共享同一个 MessageId
            Assert.Equal(sent[0].Id, sent[1].Id);
            Assert.Equal(sent[0].Id, sent[2].Id);
        }

        [Fact]
        public void Pull_RespectsArrivesAt()
        {
            var planner = new StubRoutePlanner(
                new RoutedRecipient(7, 3, TrustLevel.High),   // 延迟 3 tick
                new RoutedRecipient(8, 0, TrustLevel.Low));   // 即时
            var (world, queue, router) = MakeRig(planner);

            router.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None);

            // tick 0：只有即时的
            var at0 = router.Deliver(7, 0);
            var at8 = router.Deliver(8, 0);
            Assert.Empty(at0);
            Assert.Single(at8);

            // tick 1：延迟的仍未到达
            world.Advance();
            router.BeginTick(1);
            Assert.Empty(router.Deliver(7, 1));

            // tick 3：延迟的到达
            world.Advance();
            world.Advance();
            router.BeginTick(3);
            var at3 = router.Deliver(7, 3);
            Assert.Single(at3);
        }

        // ====================================================================
        // 投递台账：至多一次（ADR-0009 · 对齐管道 A 的 WorldHistory._deliveredKeys）
        //
        // 回归背景：InFlightQueue.Pull 曾经只按 ArrivesAt <= at 过滤、不记录
        // 「这份副本送过了没有」，于是每 tick 调一次 Deliver 就会把该收件人
        // 历史上所有已到期的消息**全量重投**。后果是主体把一条旧报告当成
        // 刚收到的（据点被反复刷新成"现在"），情报永远不过期。
        // 另一条管道（MessageBus + DueMessages）一直有台账，MessageBus.cs
        // 的注释也点名过这个死循环；本管道当时漏了。
        // ====================================================================

        [Fact]
        public void Deliver_AtMostOnce_NotRedeliveredOnLaterTicks()
        {
            var planner = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (world, queue, router) = MakeRig(planner);

            router.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None);

            // 到达的那一 tick 收到一次
            var first = router.Deliver(7, 0);
            Assert.Single(first);
            var id = first[0].Id;

            // 之后的每一 tick 都必须是空 —— 修复前这里每次都会再返回同一条
            for (int t = 1; t <= 5; t++)
            {
                world.Advance();
                router.BeginTick(t);
                Assert.True(router.Deliver(7, t).Count == 0,
                    $"tick {t} 不应重复投递已到期的消息");
            }

            // 台账留痕；副本仍在在途索引里（投影没被删，审计仍查得到）
            Assert.Equal(1, queue.DeliveredCopyCount);
            Assert.True(queue.IsCopyDelivered(id, 7));
            Assert.Equal(1, queue.Count);
            Assert.Equal(1, queue.DistinctMessageCount);
        }

        [Fact]
        public void Deliver_LedgerKey_IsMessageIdAndRecipient_NotMessageIdAlone()
        {
            // 一条消息投给两个人，副本共用同一个 MessageId。
            // 台账若只按 MessageId 记账，第二个人就永远收不到 —— 本用例钉死这个语义。
            var planner = new StubRoutePlanner(
                new RoutedRecipient(7, 0, TrustLevel.High),
                new RoutedRecipient(8, 0, TrustLevel.Low));
            var (world, queue, router) = MakeRig(planner);

            var sent = router.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None);
            var id = sent[0].Id;
            Assert.Equal(id, sent[1].Id);          // 两份共享 MessageId

            Assert.Single(router.Deliver(7, 0));
            Assert.Single(router.Deliver(8, 0));    // 7 收过不影响 8

            Assert.Equal(2, queue.DeliveredCopyCount);
            Assert.True(queue.IsCopyDelivered(id, 7));
            Assert.True(queue.IsCopyDelivered(id, 8));
        }

        [Fact]
        public void Deliver_TwoRecipients_SameMessage_EachGetsItOnce()
        {
            var planner = new StubRoutePlanner(
                new RoutedRecipient(7, 0, TrustLevel.High),
                new RoutedRecipient(8, 0, TrustLevel.Low));
            var (world, queue, router) = MakeRig(planner);

            router.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None);

            for (int t = 0; t <= 3; t++)
            {
                if (t > 0) { world.Advance(); router.BeginTick(t); }
                Assert.True(router.Deliver(7, t).Count == (t == 0 ? 1 : 0),
                    $"收件人 7 在 tick {t} 的投递次数不对");
                Assert.True(router.Deliver(8, t).Count == (t == 0 ? 1 : 0),
                    $"收件人 8 在 tick {t} 的投递次数不对");
            }
        }

        [Fact]
        public void RecordDelivered_IsIdempotent()
        {
            var planner = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (world, queue, router) = MakeRig(planner);

            var sent = router.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None);

            queue.RecordDelivered(sent[0]);
            queue.RecordDelivered(sent[0]);   // 幂等，不报错也不重复计数
            Assert.Equal(1, queue.DeliveredCopyCount);
        }

        [Fact]
        public void Cancel_DoesNotDelete_ButBlocksDelivery()
        {
            var planner = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (world, queue, router) = MakeRig(planner);

            var sent = router.Send(1, "decree", PayloadRef.Empty("d"),
                TrustLevel.High, CauseRef.None);
            var id = sent[0].Id;

            router.Cancel(id, "政变推翻", CauseRef.None);

            // 仍可按 id 查到（审计）
            Assert.True(queue.TryGet(id, out _));
            // 但不再投递
            Assert.Empty(router.Deliver(7, 0));
            // 取消本身是一条新事实
            Assert.Equal(2, world.FactCount);
        }

        [Fact]
        public void Cancel_UnknownMessage_Throws()
        {
            var planner = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (world, queue, router) = MakeRig(planner);

            Assert.Throws<SimConfigurationException>(() =>
                router.Cancel(MessageId.NewId(42, 0, 99), "不存在", CauseRef.None));
        }

        [Fact]
        public void Cancel_Twice_Throws()
        {
            var planner = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (world, queue, router) = MakeRig(planner);

            var sent = router.Send(1, "decree", PayloadRef.Empty("d"),
                TrustLevel.High, CauseRef.None);
            router.Cancel(sent[0].Id, "第一次", CauseRef.None);

            Assert.Throws<SimConfigurationException>(() =>
                router.Cancel(sent[0].Id, "第二次", CauseRef.None));
        }

        [Fact]
        public void NoRecipients_Throws()
        {
            var planner = new StubRoutePlanner();      // 空名单
            var (world, queue, router) = MakeRig(planner);

            Assert.Throws<SimConfigurationException>(() =>
                router.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None));
        }

        [Fact]
        public void DuplicateRecipient_Throws()
        {
            var planner = new StubRoutePlanner(
                new RoutedRecipient(7, 0, TrustLevel.High),
                new RoutedRecipient(7, 1, TrustLevel.Low));   // 同一收件人两次
            var (world, queue, router) = MakeRig(planner);

            Assert.Throws<SimConfigurationException>(() =>
                router.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None));
        }

        [Fact]
        public void InFlightQueue_Decide_Throws_NoDefaultPolicy()
        {
            var world = new SimWorld(42);
            var queue = new InFlightQueue(world);

            // 引擎不提供默认路由策略（ADR-0009 D4：判定权在调用方）
            Assert.Throws<SimConfigurationException>(() =>
                queue.Decide(null, world.View));
        }

        [Fact]
        public void Send_IsDeterministic_UnderSameSeed()
        {
            var p1 = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (_, _, r1) = MakeRig(p1, seed: 1234);
            var s1 = r1.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None);

            var p2 = new StubRoutePlanner(new RoutedRecipient(7, 0, TrustLevel.High));
            var (_, _, r2) = MakeRig(p2, seed: 1234);
            var s2 = r2.Send(1, "decree", PayloadRef.Empty("d"), TrustLevel.High, CauseRef.None);

            // 回放确定性：同 seed 同调用序列 → 同 MessageId
            Assert.Equal(s1[0].Id, s2[0].Id);
        }

        [Fact]
        public void Envelope_Rejects_ArrivesBeforeIssue()
        {
            Assert.Throws<SimConfigurationException>(() =>
                new MessageEnvelope(MessageId.NewId(42, 5, 0), 1, "x",
                    PayloadRef.Empty("x"), issuedAt: 10, arrivesAt: 3,
                    TrustLevel.Low, CauseRef.None));
        }
    }
}
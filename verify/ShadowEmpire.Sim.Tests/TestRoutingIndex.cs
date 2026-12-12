// TestRoutingIndex.cs · ShadowEmpire.Sim.Tests · PERF-ROUTING-03-R1
//
// InFlightQueue 复合键索引的边界与差分测试 —— rust/sim/tests/routing_index.rs
// 的逐项镜像(两侧语义必须一致,见 rust/PORTING.md)。
//
// 三套实现互为参照:
//   * InFlightQueue —— 被测新实现((recipient, arrivesAt, MessageId) 复合键,
//     SortedSet.GetViewBetween 有界区间查询);
//   * NaiveReference —— 朴素线性参考(全量过滤 + 排序,直译稳定排序不变量);
//   * LegacyPackedQueue —— 旧位打包实现的忠实拷贝,仅作差分参照:合法域内
//     比较结果集合;已知位宽缺陷用专门用例钉死,防回归。
//
// 注:MessageEnvelope.To 是 internal set(路由阶段回填),测试为覆盖任意
// 收件人域(负数 / 超出 u16)用反射回填 —— 仅测试件使用,生产代码不变。

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    // ========================================================================
    // 公共工具
    // ========================================================================

    /// <summary>确定性 LCG(差分测试不引入随机包依赖)。</summary>
    internal sealed class RoutingLcg
    {
        private ulong _state;
        public RoutingLcg(ulong seed) { _state = seed; }

        public ulong Next()
        {
            _state = _state * 6364136223846793005UL + 1442695040888963407UL;
            return _state >> 11;
        }

        public T Pick<T>(IReadOnlyList<T> xs) => xs[(int)(Next() % (ulong)xs.Count)];
    }

    public class TestRoutingIndex
    {
        private static readonly PropertyInfo ToProp =
            typeof(MessageEnvelope).GetProperty(nameof(MessageEnvelope.To));

        /// <summary>构造信封:issuedAt = min(0, arrivesAt) 保证 ≤ arrivesAt。</summary>
        private static MessageEnvelope MakeEnv(ulong idValue, int to, int arrivesAt)
        {
            var issuedAt = Math.Min(0, arrivesAt);
            var e = new MessageEnvelope(new MessageId(idValue), 1, "test",
                PayloadRef.Empty("test.v1"), issuedAt, arrivesAt, TrustLevel.Medium, CauseRef.None);
            ToProp.SetValue(e, to);
            return e;
        }

        private static (SimWorld world, InFlightQueue queue) MakeQueue()
        {
            var world = new SimWorld(42);
            return (world, new InFlightQueue(world));
        }

        /// <summary>往世界史追一条取消事实(fact id 用递增 seq 保证唯一)。</summary>
        private static void CancelMsg(SimWorld world, int worldTick, ref int seq, MessageId id)
        {
            world.Append(new MessageCancelledFact(
                FactId.NewId(42, worldTick, seq++), worldTick, CauseRef.None, id, null));
        }

        /// <summary>Pull 结果投影为 (id.Value, to) 序列,便于断言与差分比较。</summary>
        internal static List<(ulong Id, int To)> Projection(IReadOnlyList<MessageEnvelope> pulls)
            => pulls.Select(e => (e.Id.Value, e.To)).ToList();

        // ====================================================================
        // 边界用例(任务第三阶段清单逐项)
        // ====================================================================

        /// <summary>recipient 负数及超出 u16:复合键 i32 原生承载,互不串扰。</summary>
        [Fact]
        public void Recipient_Negative_And_Beyond_U16_Are_Isolated()
        {
            var (_, queue) = MakeQueue();
            // 低 16 位相同,逼出旧键的 recipient 段碰撞
            queue.Append(MakeEnv(0x0001_00AB, -1, 10));
            queue.Append(MakeEnv(0x0002_00AB, 65_535, 10));
            queue.Append(MakeEnv(0x0003_00AB, 1, 10));
            queue.Append(MakeEnv(0x0004_00AB, 65_537, 10));
            queue.Append(MakeEnv(0x0005_00AB, -65_536, 10));
            queue.Append(MakeEnv(0x0006_00AB, int.MaxValue, 10));

            var cases = new (int Recipient, ulong ExpectedId)[]
            {
                (-1, 0x0001_00AB), (65_535, 0x0002_00AB), (1, 0x0003_00AB),
                (65_537, 0x0004_00AB), (-65_536, 0x0005_00AB), (int.MaxValue, 0x0006_00AB),
            };
            foreach (var (recipient, expectedId) in cases)
            {
                Assert.Equal(new List<(ulong, int)> { (expectedId, recipient) },
                    Projection(queue.Pull(recipient, 10)));
                Assert.Empty(queue.Pull(recipient, 9));
            }
            Assert.Equal(6, queue.Count);
        }

        /// <summary>arrives_at 超出 u16:旧键回绕(65536→0),新键按真实值过滤。</summary>
        [Fact]
        public void ArrivesAt_Beyond_U16_Is_Not_Wrapped()
        {
            var (_, queue) = MakeQueue();
            queue.Append(MakeEnv(0x0100_0001, 7, 65_535));
            queue.Append(MakeEnv(0x0100_0002, 7, 65_536));
            queue.Append(MakeEnv(0x0100_0003, 7, 65_537));
            queue.Append(MakeEnv(0x0100_0004, 7, 100_000));

            Assert.Empty(queue.Pull(7, 65_534));
            Assert.Equal(new List<(ulong, int)> { (0x0100_0001, 7) }, Projection(queue.Pull(7, 65_535)));
            Assert.Equal(new List<(ulong, int)> { (0x0100_0001, 7), (0x0100_0002, 7) },
                Projection(queue.Pull(7, 65_536)));
            Assert.Equal(new List<(ulong, int)>
                {
                    (0x0100_0001, 7), (0x0100_0002, 7), (0x0100_0003, 7), (0x0100_0004, 7)
                },
                Projection(queue.Pull(7, 100_000)));

            // 旧实现对照:arrives_at=65536 打包成 0,在 at=0 就被误投
            var legacy = new LegacyPackedQueue();
            legacy.Append(MakeEnv(0x0100_0002, 7, 65_536));
            Assert.Equal(new List<(ulong, int)> { (0x0100_0002, 7) },
                legacy.Pull(7, 0, new HashSet<ulong>()));
        }

        /// <summary>跨 65536 Tick 的连续 Pull:逐 tick 验证单调可见性。</summary>
        [Fact]
        public void Pull_Across_65536_Tick_Boundary_Is_Monotonic()
        {
            var (_, queue) = MakeQueue();
            queue.Append(MakeEnv(0x0200_0001, 3, 65_534));
            queue.Append(MakeEnv(0x0200_0002, 3, 65_536));
            queue.Append(MakeEnv(0x0200_0003, 3, 131_072));

            for (int tick = 65_530; tick <= 65_540; tick++)
            {
                var expected = new List<(ulong, int)>();
                if (65_534 <= tick) expected.Add((0x0200_0001, 3));
                if (65_536 <= tick) expected.Add((0x0200_0002, 3));
                Assert.Equal(expected, Projection(queue.Pull(3, tick)));
            }
            Assert.Equal(2, queue.Pull(3, 131_071).Count);
            Assert.Equal(3, queue.Pull(3, 131_072).Count);
        }

        /// <summary>同 recipient、同 arrives_at、低 16 位相同的不同完整 MessageId:
        /// 新键按完整 id 升序(不变量 6);旧键同桶退化为插入序。</summary>
        [Fact]
        public void Same_Bucket_Distinct_Full_Message_Ids_Sort_By_Full_Id()
        {
            var (_, queue) = MakeQueue();
            // 故意按"降序"插入,验证排序来自键而非插入序
            queue.Append(MakeEnv(0x0002_0007, 5, 30));
            queue.Append(MakeEnv(0x0001_0007, 5, 30));
            queue.Append(MakeEnv(0x8000_0007, 5, 30));

            Assert.Equal(new List<(ulong, int)>
                {
                    (0x0001_0007, 5), (0x0002_0007, 5), (0x8000_0007, 5)
                },
                Projection(queue.Pull(5, 30)));
            Assert.Equal(3, queue.Count);
            Assert.Equal(3, queue.DistinctMessageCount);

            var legacy = new LegacyPackedQueue();
            legacy.Append(MakeEnv(0x0002_0007, 5, 30));
            legacy.Append(MakeEnv(0x0001_0007, 5, 30));
            Assert.Equal(new List<(ulong, int)> { (0x0002_0007, 5), (0x0001_0007, 5) },
                legacy.Pull(5, 30, new HashSet<ulong>()));
        }

        /// <summary>非顺序 append:乱序到达时间,Pull 仍按 (arrivesAt asc, messageId asc)。</summary>
        [Fact]
        public void Non_Sequential_Append_Yields_Sorted_Pull()
        {
            var (_, queue) = MakeQueue();
            foreach (var (id, arrives) in new (ulong, int)[]
            {
                (0x000A_0001, 40), (0x0009_0002, 10), (0x000B_0003, 40),
                (0x0008_0004, 10), (0x0007_0005, 70),
            })
            {
                queue.Append(MakeEnv(id, 9, arrives));
            }
            Assert.Equal(new List<(ulong, int)>
                {
                    (0x0008_0004, 9), (0x0009_0002, 9), (0x000A_0001, 9),
                    (0x000B_0003, 9), (0x0007_0005, 9)
                },
                Projection(queue.Pull(9, 100)));
            Assert.Equal(new List<(ulong, int)>
                {
                    (0x0008_0004, 9), (0x0009_0002, 9), (0x000A_0001, 9), (0x000B_0003, 9)
                },
                Projection(queue.Pull(9, 40)));
            Assert.Empty(queue.Pull(9, 9));
        }

        /// <summary>重复 Pull:结果稳定、队列无副作用。</summary>
        [Fact]
        public void Repeated_Pull_Is_Stable_And_Non_Destructive()
        {
            var (world, queue) = MakeQueue();
            int seq = 0;
            queue.Append(MakeEnv(0x0300_0001, 2, 5));
            queue.Append(MakeEnv(0x0300_0002, 2, 6));
            CancelMsg(world, 0, ref seq, new MessageId(0x0300_0002));

            var first = Projection(queue.Pull(2, 10));
            Assert.Equal(new List<(ulong, int)> { (0x0300_0001, 2) }, first);
            for (int i = 0; i < 3; i++)
                Assert.Equal(first, Projection(queue.Pull(2, 10)));
            Assert.Equal(2, queue.Count);
            Assert.Equal(0, queue.DeliveredCopyCount);
            Assert.Equal(2, queue.DistinctMessageCount);
        }

        /// <summary>取消消息:Pull 过滤,但 TryGet 仍可查(审计),计数不变。</summary>
        [Fact]
        public void Cancelled_Message_Is_Filtered_But_Still_Queryable()
        {
            var (world, queue) = MakeQueue();
            int seq = 0;
            queue.Append(MakeEnv(0x0400_0001, 4, 5));
            queue.Append(MakeEnv(0x0400_0002, 4, 5));
            CancelMsg(world, 0, ref seq, new MessageId(0x0400_0001));

            Assert.Equal(new List<(ulong, int)> { (0x0400_0002, 4) }, Projection(queue.Pull(4, 10)));
            Assert.True(queue.TryGet(new MessageId(0x0400_0001), out _), "取消后仍可按 id 查到");
            Assert.True(world.IsCancelled(new MessageId(0x0400_0001)));
            Assert.Equal(2, queue.Count);
        }

        /// <summary>已投递副本:台账按 (MessageId, RecipientId) 过滤,其他收件人不受影响。</summary>
        [Fact]
        public void Delivered_Copy_Filtered_Only_For_That_Recipient()
        {
            var (_, queue) = MakeQueue();
            queue.Append(MakeEnv(0x0500_0001, 8, 5));
            queue.Append(MakeEnv(0x0500_0001, 9, 5)); // 同 id 不同收件人
            queue.Append(MakeEnv(0x0500_0002, 8, 5));

            queue.RecordDelivered(MakeEnv(0x0500_0001, 8, 5));
            Assert.True(queue.IsCopyDelivered(new MessageId(0x0500_0001), 8));
            Assert.False(queue.IsCopyDelivered(new MessageId(0x0500_0001), 9),
                "同 id 不同收件人是独立副本");
            Assert.Equal(new List<(ulong, int)> { (0x0500_0002, 8) }, Projection(queue.Pull(8, 10)));
            Assert.Equal(new List<(ulong, int)> { (0x0500_0001, 9) }, Projection(queue.Pull(9, 10)));
            Assert.Equal(1, queue.DeliveredCopyCount);

            queue.RecordDelivered(MakeEnv(0x0500_0001, 8, 5)); // 幂等
            Assert.Equal(1, queue.DeliveredCopyCount);

            var keys = queue.GetDeliveredCopyKeys();
            Assert.Contains((new MessageId(0x0500_0001), 8), keys);
            Assert.DoesNotContain((new MessageId(0x0500_0001), 9), keys);
        }

        /// <summary>多收件人 fanout:一条消息 N 份副本,各自 Pull;重复入队同副本报错。</summary>
        [Fact]
        public void Fanout_To_Many_Recipients_Each_Gets_Exactly_One_Copy()
        {
            var (_, queue) = MakeQueue();
            var recipients = new[] { 1, 2, 65_536, -7 };
            foreach (var to in recipients)
                queue.Append(MakeEnv(0x0600_0001, to, 5));
            Assert.Equal(4, queue.Count);
            Assert.Equal(1, queue.DistinctMessageCount);

            foreach (var to in recipients)
                Assert.Equal(new List<(ulong, int)> { (0x0600_0001, to) },
                    Projection(queue.Pull(to, 5)));

            queue.RecordDelivered(MakeEnv(0x0600_0001, 1, 5));
            Assert.Empty(queue.Pull(1, 5));
            Assert.Single(queue.Pull(2, 5));

            Assert.Throws<SimConfigurationException>(
                () => queue.Append(MakeEnv(0x0600_0001, -7, 5)));
            // recipient 越出 u16 的副本键不碰撞(旧实现此处误判重复)
            queue.Append(MakeEnv(0x0600_0002, 65_536, 5));
            queue.Append(MakeEnv(0x0600_0002, 131_072, 5));
        }

        /// <summary>无匹配收件人的 Pull:空队列 / 不匹配 / 未到期,均空且无副作用。</summary>
        [Fact]
        public void Pull_Without_Matching_Recipient_Returns_Empty()
        {
            var (_, queue) = MakeQueue();
            Assert.Empty(queue.Pull(11, 1_000_000));

            queue.Append(MakeEnv(0x0700_0001, 12, 5));
            queue.Append(MakeEnv(0x0700_0002, 13, 65_536));
            Assert.Empty(queue.Pull(14, 1_000_000));
            Assert.Empty(queue.Pull(-3, 1_000_000));
            Assert.Empty(queue.Pull(12, 4));
            Assert.Equal(2, queue.Count);
        }

        /// <summary>重复入队(元组去重键)在各边界域下都必须报错。</summary>
        [Fact]
        public void Duplicate_Enqueue_Is_Rejected_In_All_Domains()
        {
            var (_, queue) = MakeQueue();
            queue.Append(MakeEnv(0x0800_0001, -1, 5));
            queue.Append(MakeEnv(0x0800_0001, 65_537, 5));
            Assert.Throws<SimConfigurationException>(() => queue.Append(MakeEnv(0x0800_0001, -1, 5)));
            Assert.Throws<SimConfigurationException>(() => queue.Append(MakeEnv(0x0800_0001, 65_537, 5)));
            Assert.True(true); // 同 recipient 同 arrives,不同 id → 不算重复:
            queue.Append(MakeEnv(0x0800_0002, -1, 5));
        }

        /// <summary>负 arrives_at(issued_at 同为负):i32 全域承载。</summary>
        [Fact]
        public void Negative_ArrivesAt_Is_Supported()
        {
            var (_, queue) = MakeQueue();
            queue.Append(MakeEnv(0x0900_0001, 6, -10));
            queue.Append(MakeEnv(0x0900_0002, 6, -5));

            Assert.Empty(queue.Pull(6, -11));
            Assert.Equal(new List<(ulong, int)> { (0x0900_0001, 6) }, Projection(queue.Pull(6, -10)));
            Assert.Equal(new List<(ulong, int)> { (0x0900_0001, 6), (0x0900_0002, 6) },
                Projection(queue.Pull(6, 0)));
        }

        /// <summary>(R2 P1 逐项镜像)MessageId 高位截断碰撞:同 seed 同 seq、
        /// tick 相差 65536 —— 完整 id 不同但低 48 位全同,旧副本键(48 位掩码)把
        /// 第二条误判"重复入队"直接丢失,旧主键(id 仅低 16 位)同桶塌缩。
        /// 新复合键必须两条并存、独立投递、台账不串号。</summary>
        [Fact]
        public void Message_Id_High_Bits_Truncation_Collision_Is_Fixed()
        {
            // 同 seed 同 seq,tick 相差 65_536 → 完整 id 不同,但低 48 位全同
            var first = MessageId.NewId(42, 0, 7);
            var second = MessageId.NewId(42, 65_536, 7);
            Assert.NotEqual(first, second); // 完整 MessageId 必须可区分两条消息
            // 构造前提:两条 id 的低 48 位(旧副本键的键域)完全相同
            Assert.Equal(first.Value & 0xFFFF_FFFF_FFFFUL, second.Value & 0xFFFF_FFFF_FFFFUL);
            Assert.Equal(first.Value & 0xFFFFUL, second.Value & 0xFFFFUL); // 低 16 位(旧主键的 id 段)也相同

            // 旧算法证明:副本键与主键双双碰撞
            const int recipient = 9;
            Assert.Equal(LegacyPackedQueue.MakeCopyKey(first, recipient),
                LegacyPackedQueue.MakeCopyKey(second, recipient)); // 旧副本键(48 位掩码)应在此暴露高位截断碰撞
            Assert.Equal(LegacyPackedQueue.MakeKey(recipient, 10, first),
                LegacyPackedQueue.MakeKey(recipient, 10, second)); // 旧主键(低 16 位 id 段)应在此暴露同桶塌缩
            // 旧实现后果:第二条副本被判"重复入队"直接拒收 —— 消息丢失
            var legacy = new LegacyPackedQueue();
            legacy.Append(MakeEnv(first.Value, recipient, 10));
            Assert.Throws<SimConfigurationException>(
                () => legacy.Append(MakeEnv(second.Value, recipient, 10)));
            Assert.Equal(1, legacy.Count); // 旧实现只存下了第一条消息

            // 新实现:两条消息同时保存、分别可见、按 (arrivesAt, messageId) 稳定排序
            var (_, queue) = MakeQueue();
            queue.Append(MakeEnv(first.Value, recipient, 10));
            queue.Append(MakeEnv(second.Value, recipient, 65_546));
            Assert.Equal(2, queue.Count); // 新实现必须同时保存两条消息
            Assert.Equal(2, queue.DistinctMessageCount);
            Assert.Single(queue.Pull(recipient, 65_545)); // 未到期的不应可见
            Assert.Equal(
                new List<(ulong, int)> { (first.Value, recipient), (second.Value, recipient) },
                Projection(queue.Pull(recipient, 65_546))); // 新实现必须把两条消息各自投出

            // 投递台账不串号:记一条不影响另一条,快照里是两个独立键
            queue.RecordDelivered(MakeEnv(first.Value, recipient, 10));
            Assert.True(queue.IsCopyDelivered(first, recipient));
            Assert.False(queue.IsCopyDelivered(second, recipient),
                "台账不得把两条消息误判为同一副本");
            Assert.Equal(new List<(ulong, int)> { (second.Value, recipient) },
                Projection(queue.Pull(recipient, 65_546))); // 已投递的第一条被过滤,第二条仍可投
            queue.RecordDelivered(MakeEnv(second.Value, recipient, 65_546));
            var keys = queue.GetDeliveredCopyKeys();
            Assert.Equal(2, keys.Count); // 台账必须区分两条消息
            Assert.Contains((first, recipient), keys);
            Assert.Contains((second, recipient), keys);
            Assert.Empty(queue.Pull(recipient, 65_546));
        }

        // ====================================================================
        // 差分测试
        // ====================================================================

        /// <summary>随机差分:新实现 vs 朴素参考 —— 结果集合与顺序全等。</summary>
        [Fact]
        public void Differential_Randomized_Against_Naive_Reference()
        {
            var (world, queue) = MakeQueue();
            var reference = new NaiveReference();
            var rng = new RoutingLcg(0x5EED_0001);
            int factSeq = 0;

            var recipients = new[] { -1, 0, 1, 7, 65_535, 65_536, 123_456 };
            var arrivals = new[] { 0, 3, 65_535, 65_536, 65_537, 100_000 };
            ulong nextId = 1;

            for (int i = 0; i < 2_000; i++)
            {
                ulong op = rng.Next() % 100;
                if (op < 50)
                {
                    int to = rng.Pick(recipients);
                    int arrives = rng.Pick(arrivals);
                    ulong low = rng.Next() % 4 == 0 ? 0x0042UL : nextId & 0xFFFF;
                    ulong id = (nextId & 0xFFFFFFFFFFFF0000UL) | low;
                    nextId++;
                    var e = MakeEnv(id, to, arrives);
                    bool acceptedNew = true;
                    try { queue.Append(e); }
                    catch (SimConfigurationException) { acceptedNew = false; }
                    Assert.Equal(reference.Append(e), acceptedNew);
                }
                else if (op < 65)
                {
                    int to = rng.Pick(recipients);
                    var due = queue.Pull(to, 100_000);
                    if (due.Count > 0)
                    {
                        var e = due[due.Count - 1];
                        reference.RecordDelivered(e);
                        queue.RecordDelivered(e);
                    }
                }
                else if (op < 77)
                {
                    int to = rng.Pick(recipients);
                    var due = queue.Pull(to, 100_000);
                    if (due.Count > 0)
                    {
                        CancelMsg(world, 0, ref factSeq, due[0].Id);
                        reference.Cancel(due[0].Id);
                    }
                }
                else
                {
                    int to = rng.Pick(recipients);
                    int at = rng.Pick(arrivals);
                    Assert.Equal(reference.Pull(to, at), Projection(queue.Pull(to, at)));
                }
                Assert.Equal(reference.Count, queue.Count);
            }

            foreach (var to in recipients)
                foreach (var at in arrivals)
                    Assert.Equal(reference.Pull(to, at), Projection(queue.Pull(to, at)));

            Assert.True(queue.Count > 0);
            Assert.True(queue.DeliveredCopyCount > 0);
            Assert.True(factSeq > 0);
        }

        /// <summary>旧实现合法域内的结果集合必须与新实现一致 —— 无回归。</summary>
        [Fact]
        public void Differential_Legacy_Within_Valid_Domain_Sets_Match()
        {
            var rng = new RoutingLcg(0x5EED_0002);
            var (world, queue) = MakeQueue();
            var legacy = new LegacyPackedQueue();
            var cancelled = new HashSet<ulong>();
            int factSeq = 0;

            var recipients = new[] { 0, 1, 99, 65_534, 65_535 };
            var arrivals = new[] { 0, 1, 999, 65_535 };

            // id 从 0x1000 起每轮 +1:保证唯一且低 16 位唯一
            for (ulong seq = 0x1000; seq < 0x1000 + 800; seq++)
            {
                int to = rng.Pick(recipients);
                int arrives = rng.Pick(arrivals);
                var e = MakeEnv(seq, to, arrives);
                queue.Append(e);
                legacy.Append(e);
                if (rng.Next() % 10 == 0)
                {
                    CancelMsg(world, 0, ref factSeq, new MessageId(seq));
                    cancelled.Add(seq);
                }
            }

            foreach (var to in recipients)
                foreach (var at in arrivals)
                    Assert.Equal(Projection(queue.Pull(to, at)),
                        legacy.Pull(to, at, cancelled));
            Assert.Equal(legacy.Count, queue.Count);
        }

        /// <summary>旧实现的 recipient 截断碰撞(D1):新实现必须消除。</summary>
        [Fact]
        public void Legacy_Recipient_Truncation_Defects_Are_Fixed()
        {
            // 旧:(MessageId, to=65536) 的副本键塌缩成 to=0 → 与 to=0 误判重复
            var legacy = new LegacyPackedQueue();
            legacy.Append(MakeEnv(0x0A00_0001, 65_536, 5));
            Assert.Throws<SimConfigurationException>(() => legacy.Append(MakeEnv(0x0A00_0001, 0, 5)));

            // 新:65536 与 0 是不同副本,各自独立投递
            var (_, queue) = MakeQueue();
            queue.Append(MakeEnv(0x0A00_0001, 65_536, 5));
            queue.Append(MakeEnv(0x0A00_0001, 0, 5));
            Assert.Equal(2, queue.Count);
            Assert.Equal(new List<(ulong, int)> { (0x0A00_0001, 65_536) },
                Projection(queue.Pull(65_536, 5)));
            Assert.Equal(new List<(ulong, int)> { (0x0A00_0001, 0) }, Projection(queue.Pull(0, 5)));

            // 旧:65537 截 u16 = 1 → 键碰撞,被判"重复"而拒绝
            var legacy2 = new LegacyPackedQueue();
            legacy2.Append(MakeEnv(0x0A00_0002, 1, 5));
            Assert.Throws<SimConfigurationException>(() => legacy2.Append(MakeEnv(0x0A00_0002, 65_537, 5)));
            Assert.Equal(1, legacy2.Count);

            // 新:两条都在
            var (_, queue2) = MakeQueue();
            queue2.Append(MakeEnv(0x0A00_0002, 1, 5));
            queue2.Append(MakeEnv(0x0A00_0002, 65_537, 5));
            Assert.Equal(2, queue2.Count);
        }
    }

    // ========================================================================
    // 朴素参考实现 —— 文档不变量的直译
    // ========================================================================

    internal sealed class NaiveReference
    {
        private readonly List<MessageEnvelope> _copies = new List<MessageEnvelope>();
        private readonly HashSet<(MessageId, int)> _delivered = new HashSet<(MessageId, int)>();
        private readonly HashSet<ulong> _cancelled = new HashSet<ulong>();
        private readonly HashSet<(MessageId, int)> _seen = new HashSet<(MessageId, int)>();

        public bool Append(MessageEnvelope e) => _seen.Add((e.Id, e.To)) && DoAdd(e);

        private bool DoAdd(MessageEnvelope e)
        {
            _copies.Add(e);
            return true;
        }

        public void RecordDelivered(MessageEnvelope e) => _delivered.Add((e.Id, e.To));

        public void Cancel(MessageId id) => _cancelled.Add(id.Value);

        public List<(ulong Id, int To)> Pull(int recipient, int at)
        {
            var picked = new List<MessageEnvelope>();
            foreach (var e in _copies)
            {
                if (e.To != recipient || e.ArrivesAt > at) continue;
                if (_cancelled.Contains(e.Id.Value)) continue;
                if (_delivered.Contains((e.Id, e.To))) continue;
                picked.Add(e);
            }
            picked.Sort((a, b) =>
            {
                int c = a.ArrivesAt.CompareTo(b.ArrivesAt);
                return c != 0 ? c : a.Id.Value.CompareTo(b.Id.Value);
            });
            return TestRoutingIndex.Projection(picked);
        }

        public int Count => _copies.Count;
    }

    // ========================================================================
    // 旧位打包实现的忠实拷贝 —— 仅测试参照(PERF-ROUTING-03-R1 之前的代码)
    // ========================================================================

    internal sealed class LegacyPackedQueue
    {
        private readonly SortedDictionary<ulong, List<MessageEnvelope>> _byRecipient =
            new SortedDictionary<ulong, List<MessageEnvelope>>();
        private readonly Dictionary<ulong, MessageEnvelope> _byCopies =
            new Dictionary<ulong, MessageEnvelope>();
        private readonly HashSet<ulong> _deliveredCopies = new HashSet<ulong>();

        // internal:高位截断回归测试直接断言旧键碰撞
        // (镜像 Rust 测试直接调 make_copy_key / make_key 的写法)
        internal static ulong MakeCopyKey(MessageId id, int recipient)
            => (id.Value & 0xFFFFFFFFFFFFUL) | ((ulong)(ushort)recipient << 48);

        internal static ulong MakeKey(int recipient, int arrivesAt, MessageId id)
        {
            unchecked
            {
                return ((ulong)(uint)recipient << 32) | ((ulong)(ushort)arrivesAt << 16)
                    | (id.Value & 0xFFFFUL);
            }
        }

        public void Append(MessageEnvelope envelope)
        {
            ulong copyKey = MakeCopyKey(envelope.Id, envelope.To);
            if (_byCopies.ContainsKey(copyKey))
                throw new SimConfigurationException(
                    $"Duplicate message copy in InFlightQueue: {envelope.Id} -> agent {envelope.To}");
            _byCopies[copyKey] = envelope;
            ulong key = MakeKey(envelope.To, envelope.ArrivesAt, envelope.Id);
            if (!_byRecipient.TryGetValue(key, out var list))
            {
                list = new List<MessageEnvelope>(1);
                _byRecipient[key] = list;
            }
            list.Add(envelope);
        }

        public List<(ulong Id, int To)> Pull(int recipient, int at, HashSet<ulong> cancelled)
        {
            var result = new List<(ulong, int)>();
            foreach (var kvp in _byRecipient)
            {
                ulong key = kvp.Key;
                int keyRecipient = (int)(key >> 32);
                if (keyRecipient != recipient) continue;
                int keyArrives = (int)((key >> 16) & 0xFFFF);
                if (keyArrives > at) continue;
                foreach (var env in kvp.Value)
                {
                    if (cancelled.Contains(env.Id.Value)) continue;
                    if (_deliveredCopies.Contains(MakeCopyKey(env.Id, env.To))) continue;
                    result.Add((env.Id.Value, env.To));
                }
            }
            return result;
        }

        public int Count => _byCopies.Count;
    }
}

// SameTickOrderingTests.cs · ShadowEmpire.Sim.Tests · xUnit regression suite
//
// 硬约束 6「可复现排序」的回归测试。
//
// 背景与**出处留痕**：本文件的上一版随「公共面纯化」批次被一并删除。与同批删除的
// TargetRetractionTests / CompositeTargetTests 不同，那两个守的机制（目标撤回、复合目标
// 对称性）已随 RefKind / TargetRole 下沉调用方、EventEngine 构造函数不再接收
// ITargetStateProvider，删除是合理的；而 EventEngine.ComparePendingStable 至今仍是
// 活代码（EventEngine.cs:201 定义、:238 使用），删掉它等于让硬约束 6 失去唯一守卫。
//
// 本版是 **2026-09-28 按当前 API 重建**的，不是原文件的原样保留 —— 原版引用的
// RefKind / TargetRole / ITargetStateProvider 均已不在引擎内。重建决策待正式确认：
// 若「公共面纯化」确实有意连本文件一并删除，应走一次显式决议而非留在工作树里，
// 免得后来人误以为它一直是引擎测试的一部分。
//
// 守护的机制：EventEngine 对同一 tick 到期计划的处理序
//   ScheduledTick 升序 → Tiebreak 升序 → Id 升序（兜底全序）
// 其中 Tiebreak 在 PendingOccurrence **创建时**由 (worldSeed, "tiebreak.<pendingId>")
// 抽出，与推进次数、提交顺序无关。
//
// 本文件**不改任何机制**——只断言既有行为在代码里成立。

using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    /// <summary>
    /// 同 tick 到期计划的稳定序回归（硬约束 6）。
    /// </summary>
    public class SameTickOrderingTests
    {
        // ====================================================================
        // 装配辅助
        // ====================================================================

        private static EventEngine NewEngine(int seed)
        {
            var world = new TestWorldState(seed);
            var history = new WorldHistory();
            var reader = new WorldStateReader(world);
            return new EventEngine(world, history, reader);
        }

        /// <summary>
        /// 构造一条无附加条件的决议。引擎侧不重算条件（RevalidationMode 已删除），
        /// 空 ConditionSet 在提交时直接通过。
        /// </summary>
        private static Resolution MakeResolution(string tag, int scheduledTick)
        {
            return new Resolution
            {
                ResolvedTick = 0,
                ScheduledTick = scheduledTick,
                Initiator = new TestTarget("a"),
                Targets = new List<ITarget>(),
                Conditions = new ConditionSet { Mode = ConditionMode.All },
                Skeleton = new EventSkeleton
                {
                    EventType = "Ordering",
                    Secrecy = 0,
                    Level = 0,
                    Description = tag,
                },
                Outcome = ResolutionOutcome.Passed,
                Status = ResolutionStatus.Waiting,
            };
        }

        private static List<PendingOccurrence> SubmitAll(EventEngine engine, int count, int scheduledTick)
        {
            var pendings = new List<PendingOccurrence>();
            for (int i = 0; i < count; i++)
            {
                var p = engine.SubmitResolution(MakeResolution("t" + i, scheduledTick));
                Assert.NotNull(p);
                pendings.Add(p);
            }
            return pendings;
        }

        // ====================================================================
        // ① 稳定序：同一 tick 到期 → 按 Tiebreak 升序处理
        // ====================================================================

        [Fact]
        public void 同一tick到期的多条计划_处理序按Tiebreak升序()
        {
            var engine = NewEngine(seed: 42);
            var pendings = SubmitAll(engine, count: 8, scheduledTick: 10);

            // 防呆：Tiebreak 必须真的互不相同，否则本例会退化成"按 Id 升序"而假通过。
            var distinct = new HashSet<double>();
            foreach (var p in pendings) distinct.Add(p.Tiebreak);
            Assert.Equal(pendings.Count, distinct.Count);

            var produced = engine.AdvanceTo(10);
            Assert.Equal(8, produced.Count);

            // 期望序 = 按 Tiebreak 升序排过的提交序
            var expected = new List<PendingOccurrence>(pendings);
            expected.Sort((a, b) => a.Tiebreak.CompareTo(b.Tiebreak));

            for (int i = 0; i < expected.Count; i++)
            {
                Assert.Equal(expected[i].FromResolution, produced[i].FromResolution);
            }
        }

        // ====================================================================
        // ② Tiebreak 在创建时取定 —— 与推进次数无关
        // ====================================================================

        [Fact]
        public void Tiebreak在创建时取定_推进后不变()
        {
            var engine = NewEngine(seed: 42);
            var pendings = SubmitAll(engine, count: 4, scheduledTick: 10);

            var before = new List<double>();
            foreach (var p in pendings) before.Add(p.Tiebreak);

            engine.AdvanceTo(5);    // 未到期的一次推进
            engine.AdvanceTo(10);   // 到期推进

            for (int i = 0; i < pendings.Count; i++)
            {
                Assert.Equal(before[i], pendings[i].Tiebreak);
            }
        }

        // ====================================================================
        // ③ 硬约束 6 的核心：同种子两次装配 → 处理序逐位相同
        // ====================================================================

        [Fact]
        public void 同种子两次装配_同tick处理序逐位相同()
        {
            var first = RunOnce(seed: 999, count: 12);
            var second = RunOnce(seed: 999, count: 12);

            Assert.Equal(first.Count, second.Count);
            for (int i = 0; i < first.Count; i++)
            {
                Assert.Equal(first[i], second[i]);
            }
        }

        /// <summary>
        /// 跑一遍并返回按稳定序落地的决议 Id 列表。
        /// 装配不复用实例——复用会掩盖"状态泄漏到下一次运行"的错误。
        /// </summary>
        private static List<int> RunOnce(int seed, int count)
        {
            var engine = NewEngine(seed);
            var pendings = SubmitAll(engine, count, scheduledTick: 10);

            var expected = new List<PendingOccurrence>(pendings);
            expected.Sort((a, b) => a.Tiebreak.CompareTo(b.Tiebreak));

            var produced = engine.AdvanceTo(10);
            var fromResolutions = new List<int>();
            foreach (var e in produced) fromResolutions.Add(e.FromResolution);
            return fromResolutions;
        }

        // ====================================================================
        // ④ Id 兜底：Tiebreak 相同时按 Id 升序，保证全序不塌陷
        // ====================================================================

        [Fact]
        public void Tiebreak相同时_按Id升序兜底保证全序()
        {
            var engine = NewEngine(seed: 42);
            var pendings = SubmitAll(engine, count: 6, scheduledTick: 10);

            // 人为制造 Tiebreak 碰撞：全部置 0
            foreach (var p in pendings) p.Tiebreak = 0d;

            var ids = new List<int>();
            foreach (var p in pendings) ids.Add(p.Id);
            ids.Sort();

            var produced = engine.AdvanceTo(10);
            Assert.Equal(ids.Count, produced.Count);
            for (int i = 0; i < ids.Count; i++)
            {
                Assert.Equal(ids[i], produced[i].FromResolution);
            }
        }

        // ====================================================================
        // ⑤ 插入序无关：多插一条不同 tick 的计划，不影响同 tick 子集的相对序
        // ====================================================================

        [Fact]
        public void 插入一条异tick计划_同tick子集相对序不变()
        {
            var baseline = OrderOf(seed: 7, count: 6, scheduledTick: 10, insertOther: false);

            var engine = NewEngine(seed: 7);
            SubmitAll(engine, count: 6, scheduledTick: 10);
            engine.SubmitResolution(MakeResolution("other", scheduledTick: 3));   // 异 tick
            var produced = engine.AdvanceTo(10);

            // 异 tick 者先落地（ScheduledTick 升序），其后的同 tick 子集相对序必须不变
            Assert.Equal("other", produced[0].Description);
            var perturbed = new List<int>();
            for (int i = 1; i < produced.Count; i++) perturbed.Add(produced[i].FromResolution);

            Assert.Equal(baseline, perturbed);
        }

        private static List<int> OrderOf(int seed, int count, int scheduledTick, bool insertOther)
        {
            var engine = NewEngine(seed);
            SubmitAll(engine, count, scheduledTick);
            if (insertOther) engine.SubmitResolution(MakeResolution("other", 3));

            var produced = engine.AdvanceTo(scheduledTick);
            var result = new List<int>();
            foreach (var e in produced)
            {
                if (e.Description == "other") continue;
                result.Add(e.FromResolution);
            }
            return result;
        }
    }
}

// SameTickOrderingTests.cs · ShadowEmpire.Sim.Tests · xUnit regression suite
//
// 同一 tick 顺序随机化 + priority / interruptible 激活（2026-09-25 · 用户「必要的随机」）。
//
// 对应用户原话：
//   「假设 甲称帝，张山要去杀它，刚好时在同一天。那么必须是随机的，
//     可能甲称帝，张山再杀，也可能反过来。如果张山杀人成功，称帝就没有这件事了。」
//   —— 直接体现为 O5：**两种先后都必须可达**，且"先杀成功 → 称帝不发生"。
//
// 同时守护 ADR-0006 D8 的初衷：
//   ① 同种子逐位可复现（O1）
//   ② 新增一个计划**不改变已有计划的排序键**（O6）——"tick 级批次洗牌"做不到这一点

using System;
using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class SameTickOrderingTests
    {
        // ====================================================================
        // 构造工具
        // ====================================================================

        private sealed class Rig
        {
            public WorldState World { get; private set; }
            public WorldHistory History { get; private set; }
            public EventEngine Engine { get; private set; }
            public Dictionary<string, RetractionTrigger> Triggers { get; private set; }

            public static Rig Build(int seed)
            {
                var r = new Rig();
                r.World = new WorldState(seed: seed);
                r.History = new WorldHistory();
                var reader = new WorldStateReader(r.World);
                r.Triggers = new Dictionary<string, RetractionTrigger>();
                r.Engine = new EventEngine(
                    r.World, r.History, reader,
                    new ScriptedTargetStates(r.Triggers), new EntityRegistry());
                return r;
            }

            public PendingOccurrence Submit(
                int tick, string eventType, string targetId = "npc_target",
                PriorityLevel priority = PriorityLevel.Medium, bool interruptible = true)
            {
                return Engine.SubmitResolution(new Resolution
                {
                    ResolvedTick = 0,
                    ScheduledTick = tick,
                    Initiator = new SubjectRef(RefKind.SimEngine, "seed"),
                    Targets = new List<TargetRef>
                    {
                        new TargetRef(RefKind.Npc, targetId, TargetRole.Primary, 1.0),
                    },
                    Conditions = new ConditionSet
                    {
                        Mode = ConditionMode.All,
                        RevalMode = RevalidationMode.None,
                    },
                    Skeleton = new EventSkeleton
                    {
                        EventType = eventType,
                        Secrecy = 1,
                        Level = 3,
                        Description = eventType,
                    },
                    Outcome = ResolutionOutcome.Passed,
                    Status = ResolutionStatus.Waiting,
                    Priority = priority,
                    Interruptible = interruptible,
                });
            }

            public List<string> ProduceTypes(int tick)
            {
                var list = new List<string>();
                foreach (var e in Engine.AdvanceTo(tick)) list.Add(e.EventType);
                return list;
            }
        }

        // ====================================================================
        // O1 · 同种子逐位可复现（ADR-0001）
        // ====================================================================

        [Fact]
        public void O1_SameSeed_ProducesIdenticalOrder()
        {
            var first = Signature(seed: 7);
            var second = Signature(seed: 7);

            Assert.Equal(first, second);
        }

        private static string Signature(int seed)
        {
            var r = Rig.Build(seed);
            r.Submit(tick: 5, eventType: "Alpha");
            r.Submit(tick: 5, eventType: "Beta");
            r.Submit(tick: 5, eventType: "Gamma");
            return string.Join(">", r.ProduceTypes(tick: 5));
        }

        // ====================================================================
        // O2 · 随机性真随种子变化（不是"看起来随机"的固定置换）
        // ====================================================================

        [Fact]
        public void O2_DifferentSeedsYieldDifferentOrders()
        {
            var seen = new HashSet<string>();
            for (int seed = 1; seed <= 30; seed++)
            {
                seen.Add(Signature(seed));
            }

            // 30 个种子若只出一种顺序 = 随机化没生效
            Assert.True(seen.Count > 1,
                "30 个种子只产出一种顺序，说明同一 tick 排序没有随机化：" + string.Join(" | ", seen));
        }

        // ====================================================================
        // O3 · priority 生效（D8.6.1 首次被消费）
        // ====================================================================

        [Fact]
        public void O3_HigherPriorityLandsFirst_RegardlessOfIdOrTiebreak()
        {
            var r = Rig.Build(seed: 3);
            r.Submit(tick: 5, eventType: "Low",  priority: PriorityLevel.Low);
            r.Submit(tick: 5, eventType: "High", priority: PriorityLevel.Critical);

            Assert.Equal(new List<string> { "High", "Low" }, r.ProduceTypes(tick: 5));
        }

        // ====================================================================
        // O4 · interruptible 生效（D8.6.2 首次被消费）
        // ====================================================================

        [Fact]
        public void O4_NonInterruptibleLandsFirst_EvenWhenSubmittedLater()
        {
            var r = Rig.Build(seed: 3);
            r.Submit(tick: 5, eventType: "Yielder", interruptible: true);
            r.Submit(tick: 5, eventType: "Refuser", interruptible: false);

            // "不让路"者先落地 —— 与 id / tiebreak 无关
            Assert.Equal(new List<string> { "Refuser", "Yielder" }, r.ProduceTypes(tick: 5));
        }

        // ====================================================================
        // O5 · ★ 用户原话：甲称帝 vs 张山暗杀（同一 tick，两种先后都必须可达）
        // ====================================================================

        [Fact]
        public void O5_CoronationVsAssassination_BothOrdersReachable()
        {
            var outcomes = new HashSet<string>();

            for (int seed = 1; seed <= 40; seed++)
            {
                outcomes.Add(CoronationVsAssassination(seed));
            }

            // 用户要的两种结果，缺一不可：
            //   ① 甲先称帝 → 称帝已成事实，随后被杀
            //   ② 张山先杀成功 → **称帝不发生**（目标无效）
            Assert.Contains("Coronation>Assassination", outcomes);
            Assert.Contains("Assassination", outcomes);
        }

        [Fact]
        public void O5b_AssassinationFirst_VoidsTheCoronation_NotTheOtherWayRound()
        {
            // 无论哪种先后，「杀成功 → 称帝不发生」这条单向因果必须成立；
            // 反向不成立（称帝先落地不会让暗杀作废 —— 称帝不是暗杀的目标）
            for (int seed = 1; seed <= 40; seed++)
            {
                string sig = CoronationVsAssassination(seed);
                Assert.True(
                    sig == "Coronation>Assassination" || sig == "Assassination",
                    "非法结果序列：" + sig);
            }
        }

        /// <summary>
        /// 返回产出序列签名。两种合法结果：
        ///   "Assassination"            = 先杀成功 → 称帝被目标门撤回（未发生）
        ///   "Coronation>Assassination" = 先称帝 → 已成事实，随后被杀
        /// </summary>
        private static string CoronationVsAssassination(int seed)
        {
            var r = Rig.Build(seed);

            // 游戏层的事实：暗杀成功 → 甲死（这就是"实际游戏必须返回"的目标状态）
            r.Engine.OnEventOccurred += ev =>
            {
                if (ev.EventType == "Assassination")
                    r.Triggers["jia"] = RetractionTrigger.TargetDeath;
            };

            r.Submit(tick: 5, eventType: "Coronation", targetId: "jia");
            r.Submit(tick: 5, eventType: "Assassination", targetId: "jia");

            return string.Join(">", r.ProduceTypes(tick: 5));
        }

        // ====================================================================
        // O6 · 新增一个计划**不改变已有计划**的排序键（D8 初衷的守护）
        // ====================================================================

        [Fact]
        public void O6_AddingAPlanDoesNotReshuffleTheExistingOnes()
        {
            var r = Rig.Build(seed: 11);
            var alpha = r.Submit(tick: 5, eventType: "Alpha");
            var beta = r.Submit(tick: 5, eventType: "Beta");

            double alphaKey = alpha.Tiebreak;
            double betaKey = beta.Tiebreak;
            bool alphaWasFirst = alphaKey < betaKey;

            // 同一 tick 再插入一个计划
            r.Submit(tick: 5, eventType: "Gamma");

            // 已有两个计划的键**一个字节都没变** → 它们的相对先后不变
            Assert.Equal(alphaKey, alpha.Tiebreak);
            Assert.Equal(betaKey, beta.Tiebreak);
            Assert.Equal(alphaWasFirst, alpha.Tiebreak < beta.Tiebreak);
        }

        // ====================================================================
        // O7 · tiebreak 键的取值域与克隆稳定性
        // ====================================================================

        [Fact]
        public void O7_TiebreakIsInUnitRangeAndSurvivesClone()
        {
            var r = Rig.Build(seed: 5);
            var p = r.Submit(tick: 5, eventType: "Alpha");

            Assert.InRange(p.Tiebreak, 0.0, 1.0);
            Assert.NotEqual(0.0, p.Tiebreak);                 // 不是恒零（否则随机化形同虚设）

            var clone = p.Clone();
            Assert.Equal(p.Tiebreak, clone.Tiebreak);         // 克隆不得重掷
            Assert.Equal(p.Id, clone.Id);
        }

        // ====================================================================
        // O8 · 不同到期 tick 仍按 tick 优先（随机化不得越过预定 tick）
        // ====================================================================

        [Fact]
        public void O8_ScheduledTickStillDominatesTheRandomTiebreak()
        {
            var r = Rig.Build(seed: 9);

            // 先提交晚到期的（id 小），再提交早到期的（id 大）
            r.Submit(tick: 9, eventType: "Late");
            r.Submit(tick: 5, eventType: "Early");

            Assert.Equal(new List<string> { "Early", "Late" }, r.ProduceTypes(tick: 9));
        }
    }
}

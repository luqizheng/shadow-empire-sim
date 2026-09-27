// CompositeTargetTests.cs · ShadowEmpire.Sim.Tests · 复合目标回归（2026-09-25 · Q87 已裁）
//
// 用户裁定：「**目标可以是复合目标，sim 引擎要支持，怎样使用是实际游戏设计的问题**」
// → 引擎负责**能表达**（一对关系）；怎么用属游戏层。

using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class CompositeTargetTests
    {
        [Fact]
        public void C1_PlainTargetIsNotComposite()
        {
            var t = new TargetRef(RefKind.Npc, "npc_a", TargetRole.Primary, 1.0);

            Assert.False(t.IsComposite);
            Assert.Null(t.SecondaryId);
            Assert.Contains("Primary(Npc:npc_a", t.ToString());
        }

        [Fact]
        public void C2_PairIsExpressedAndSurvivesClone()
        {
            var t = new TargetRef(
                RefKind.Npc, "npc_a",
                RefKind.Npc, "npc_b",
                TargetRole.Primary, 1.0);

            Assert.True(t.IsComposite);
            Assert.Contains("↔", t.ToString());

            var c = t.Clone();
            Assert.True(c.IsComposite);
            Assert.Equal("npc_a", c.Id);
            Assert.Equal("npc_b", c.SecondaryId);
            Assert.Equal(RefKind.Npc, c.SecondaryKind);
            Assert.Equal(TargetRole.Primary, c.Role);
        }

        [Fact]
        public void C3_CrossKindPairIsAlsoExpressible()
        {
            // 引擎只负责"能表达" —— 跨种类的一对（人物 ↔ 势力）也装得下
            var t = new TargetRef(
                RefKind.Npc, "npc_a",
                RefKind.Faction, "beiming",
                TargetRole.Primary, 0.7);

            Assert.True(t.IsComposite);
            Assert.Equal(RefKind.Faction, t.SecondaryKind);
            Assert.Contains("Faction:beiming", t.ToString());
        }

        [Fact]
        public void C4_EngineCarriesWithoutInterpreting()
        {
            // 引擎**不解释**复合目标的语义：照常只按 Role 判定作用面，
            // 复合语义（哪一方死了算无效）由游戏层在 ITargetStateProvider 里决定。
            var pair = new TargetRef(
                RefKind.Npc, "npc_a", RefKind.Npc, "npc_b",
                TargetRole.Primary, 1.0);
            var bystander = new TargetRef(
                RefKind.Npc, "npc_c", RefKind.Npc, "npc_d",
                TargetRole.Bystander, 0.0);

            Assert.True(RetractionPolicy.IsRetractionScope(pair.Role));
            Assert.False(RetractionPolicy.IsRetractionScope(bystander.Role));
        }

        // ====================================================================
        // C5 / C6 · 复合目标的撤回判据（**对称** · 2026-09-25 T50 前半）
        //
        // 🗓️ 留痕：C5/C6 首版把"未裁定的**非对称**现行为"钉住 ——
        //   `GameEntityStates.EvaluateTarget` 只看 `Id`（第一方）→ **甲死会挡、某人死不挡**。
        //   用户 2026-09-25 拍板 **B** 后改为**对称**：任一方失效即失效。
        //   → **C6 的断言随之翻转**（原 `Assert.True` 锁旧行为 → 现 `Assert.False` 锁新行为）。
        //   承 ADR-0008 待裁定 #11 的同款做法（缺陷断言翻转后锁正确行为）。
        // ====================================================================

        [Fact]
        public void C5_CompositeTarget_FirstPartyDead_GateSaysInvalid()
        {
            var provider = new ScriptedTargetStates(new Dictionary<string, RetractionTrigger>
            {
                { "jia", RetractionTrigger.TargetDeath },   // 甲（第一方）已死
            });

            var pair = new TargetRef(
                RefKind.Npc, "jia", RefKind.Npc, "mou", TargetRole.Primary, 1.0);

            var r = RetractionPolicy.Evaluate(new List<TargetRef> { pair }, provider);

            Assert.False(r.IsValid);                                  // 门判**无效**
            Assert.Equal(RetractionTrigger.TargetDeath, r.Trigger);
            Assert.Equal("jia", r.TargetId);
        }

        [Fact]
        public void C6_CompositeTarget_SecondPartyDead_GateAlsoSaysInvalid_Symmetric()
        {
            var provider = new ScriptedTargetStates(new Dictionary<string, RetractionTrigger>
            {
                { "mou", RetractionTrigger.TargetDeath },   // 某人（**第二方**）已死
            });

            var pair = new TargetRef(
                RefKind.Npc, "jia", RefKind.Npc, "mou", TargetRole.Primary, 1.0);

            var r = RetractionPolicy.Evaluate(new List<TargetRef> { pair }, provider);

            // ✅ **对称**：第二方死也判无效（与 C5 的第一方死一致）
            Assert.False(r.IsValid);
            Assert.Equal(RetractionTrigger.TargetDeath, r.Trigger);
            Assert.Equal("mou", r.TargetId);
        }
    }
}

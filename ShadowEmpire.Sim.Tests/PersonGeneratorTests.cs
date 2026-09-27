// PersonGeneratorTests.cs · 引擎侧 §15.4 / §15.5 机制测试（R5-C W1-W2 · 2026-09-22）
//
// 引擎侧硬判据（sim/README §3）：本文件**不读任何数据文件**，
// 删掉 sim/data/ 后必须仍然全绿。所有数值来自 TuningParams 默认值 + 内存构造的 NationState。

using System.Collections.Generic;
using Xunit;
using ShadowEmpire.Sim;

namespace ShadowEmpire.Sim.Tests
{
    public class PersonGeneratorTests
    {
        private static NationState MakeNation(
            float stability = 60f,
            float hawk = 55f,
            float dove = 45f,
            CentralLocalStructure structure = CentralLocalStructure.Unitary)
        {
            return new NationState
            {
                Name = "test-nation",
                Structure = structure,
                Ethnicity = EthnicComposition.Pluralist,
                MinPopSensitivity = 30f,
                Stability = stability,
                FactionHawkPower = hawk,
                FactionDovePower = dove,
                PublicWarSupport = 50f,
                FearLevel = 50f,
                Npcs = new List<NpcStance>
                {
                    new NpcStance(System.Guid.Empty, new AxisVector { Organization = 1f }, 1f),
                },
            };
        }

        // ---------- §15.4 原型判定（5 轴签名） ----------

        [Theory]
        [InlineData(2f, -1f, -2f, ReactionPrototype.Pivotal)]      // |央地| ≥ 2 且 组织 < 0
        [InlineData(0f, -1f, 2f, ReactionPrototype.Wave)]          // 组织 > 0 且 外压 < 0
        [InlineData(-1f, 0f, 1f, ReactionPrototype.Coalition)]     // 兜底
        public void ReactionMatrix_ClassifiesByAxisSignature(
            float centralLocal, float externalPressure, float organization, ReactionPrototype expected)
        {
            var v = new AxisVector
            {
                CentralLocal = centralLocal,
                ExternalPressure = externalPressure,
                Organization = organization,
            };
            Assert.Equal(expected, ReactionMatrix.Classify(v));
        }

        [Fact]
        public void ReactionMatrix_WaveAloneCarriesFengShengMultiplier()
        {
            var t = new TuningParams();
            Assert.Equal(1f, ReactionMatrix.ModulationFor(ReactionPrototype.Wave, t).FengShengMul, 4);
            Assert.Equal(0f, ReactionMatrix.ModulationFor(ReactionPrototype.Pivotal, t).FengShengMul, 4);
            Assert.Equal(0f, ReactionMatrix.ModulationFor(ReactionPrototype.Coalition, t).FengShengMul, 4);
        }

        // ---------- §15.5 生成器：确定性 / 边界 / 悬空 ----------

        [Fact]
        public void Generate_IsDeterministicForSameStream()
        {
            var t = new TuningParams();
            var nation = MakeNation();

            var r1 = PersonGenerator.Generate(Request(nation), t, new SimRNG(42, "world.gen"));
            var r2 = PersonGenerator.Generate(Request(nation), t, new SimRNG(42, "world.gen"));

            Assert.Equal(r1.Person.NpcId, r2.Person.NpcId);
            Assert.Equal(r1.Person.Ability, r2.Person.Ability, 6);
            Assert.Equal(r1.Person.Vanity, r2.Person.Vanity, 6);
            Assert.Equal(r1.Person.Side, r2.Person.Side);
        }

        [Fact]
        public void Generate_TemplateOffset_IsAppliedVerbatim()
        {
            var t = new TuningParams();
            var nation = MakeNation();
            var rng = new SimRNG(1, "world.gen");

            var r = PersonGenerator.Generate(Request(nation), t, rng);
            // 兜底原型 = 务实合作者（能力 +5 / 野心 +5 / 腐败 +5），信仰偏移 0
            Assert.Equal(PersonTemplateKind.Pragmatist, r.Person.Template);
        }

        [Fact]
        public void Generate_EmptyRoster_IsAllowed()
        {
            var t = new TuningParams();
            var nation = MakeNation();
            nation.Npcs = new List<NpcStance>();
            var r = PersonGenerator.Generate(Request(nation), t, new SimRNG(3, "world.gen"));
            Assert.False(r.IsVacant);
            Assert.Empty(r.Person.RelationEdges);
        }

        [Fact]
        public void Generate_VacantBelowStabilityThreshold()
        {
            var t = new TuningParams();
            var nation = MakeNation(stability: 19.9f);
            var r = PersonGenerator.Generate(Request(nation), t, new SimRNG(4, "world.gen"));
            Assert.True(r.IsVacant);
            Assert.Null(r.Person);
        }

        [Fact]
        public void Ledger_EnforcesFrequencyCaps()
        {
            var ledger = new PersonGenerationLedger();

            Assert.True(ledger.TryConsume("n", PersonTrigger.InheritanceCrisis, 1, out _));
            Assert.False(ledger.TryConsume("n", PersonTrigger.InheritanceCrisis, 2, out var reason));
            Assert.Contains("A 类", reason);

            // B / E 类无独立上限
            for (int i = 0; i < 5; i++)
                Assert.True(ledger.TryConsume("n", PersonTrigger.FactionStruggle, i + 1, out _));

            // D 类 5 tick 冷却
            Assert.True(ledger.TryConsume("n", PersonTrigger.WarAttrition, 1, out _));
            Assert.False(ledger.TryConsume("n", PersonTrigger.WarAttrition, 3, out _));
            Assert.True(ledger.TryConsume("n", PersonTrigger.WarAttrition, 6, out _));

            // C 类 2 次/局
            Assert.True(ledger.TryConsume("n", PersonTrigger.PuppetDivision, 1, out _));
            Assert.True(ledger.TryConsume("n", PersonTrigger.PuppetDivision, 2, out _));
            Assert.False(ledger.TryConsume("n", PersonTrigger.PuppetDivision, 3, out _));
        }

        private static PersonGenerationRequest Request(NationState nation)
        {
            return new PersonGenerationRequest
            {
                Nation = nation,
                RoleSlot = PersonRoleSlot.Commander,
                Trigger = PersonTrigger.FactionStruggle,
                TickNumber = 1,
            };
        }
    }
}
